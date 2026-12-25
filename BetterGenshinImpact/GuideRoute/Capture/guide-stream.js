// BetterGI 视频跟跑：提前读取 B 站播放器已缓冲的画面，交给程序识别小地图（见 Docs/design/guide-route.md 第 6 节）。
// 拦截播放器写入缓冲区的压缩数据 → 按播放位置选分片解码 → 每 0.5 秒取一帧写入共享内存。
// 只旁路读取数据，任何错误都只停用本功能，不影响播放。
// 离线生成全程路线时，另外自己请求整个视频的分片，送入同一个解码队列（第 18 节）。
(() => {
    'use strict';
    const webview = window.chrome && window.chrome.webview;
    if (window.top !== window || window.__bgiGuideStream || !webview || !window.MediaSource
        || !/(^|\.)bilibili\.com$/i.test(location.hostname)) {
        return;
    }
    Object.defineProperty(window, '__bgiGuideStream', { value: true });

    /** 取样间隔（秒，视频时间） */
    const SAMPLE_INTERVAL = 0.5;
    /** 播放位置之前多少秒内没识别的分片仍然补上 */
    const BEHIND_SECONDS = 60;
    /** 留存的压缩数据上限，超出时先丢弃离播放位置最远的分片 */
    const MAX_BYTES = 64 * 1024 * 1024;
    /** 最多保留几个数据源：起播时会先后创建 HEVC、AVC 两个，悬停预览也会创建 */
    const MAX_STREAMS = 4;
    /** 离线生成时最多同时持有几个分片：正在解码的 1 个，提前下载的 1 个 */
    const MAX_READY = 2;
    /** 离线生成的单次请求超时（毫秒） */
    const REQUEST_TIMEOUT = 30000;
    /** UP 主头像的边长（像素），与 GuideAvatar.Size 一致 */
    const AVATAR_SIZE = 64;

    const post = (message) => {
        try {
            webview.postMessage(message);
        } catch (_) {
            // 页面卸载期间发送失败可以忽略
        }
    };

    // ===== 等待与唤醒：用事件而不是定时器，小窗隐藏后定时器会被浏览器限速 =====

    let waiters = [];
    const signal = () => {
        const list = waiters;
        waiters = [];
        list.forEach((resolve) => resolve());
    };
    const nextSignal = () => new Promise((resolve) => waiters.push(resolve));

    // ===== fMP4 解析：只读取解码需要的几个 box =====

    /** 遍历 [start, end) 内完整的 box，遇到不完整的 box 时停止 */
    const boxes = function* (view, start, end) {
        while (start + 8 <= end) {
            let size = view.getUint32(start);
            let header = 8;
            if (size === 1 && start + 16 <= end) {
                size = Number(view.getBigUint64(start + 8));
                header = 16;
            }
            if (size < header || start + size > end) {
                return;
            }
            const type = String.fromCharCode(view.getUint8(start + 4), view.getUint8(start + 5),
                view.getUint8(start + 6), view.getUint8(start + 7));
            yield { type, start, body: start + header, end: start + size };
            start += size;
        }
    };

    /** 按路径查找子 box，例如 find(view, moov, 'trak', 'mdia', 'mdhd') */
    const find = (view, box, ...path) => {
        for (const type of path) {
            box = box && [...boxes(view, box.body, box.end)].find((child) => child.type === type);
        }
        return box || null;
    };

    /** 解析初始化分片：时间单位、解码参数、样本默认值 */
    const parseInit = (view, moov, mime) => {
        const mdhd = find(view, moov, 'trak', 'mdia', 'mdhd');
        const stsd = find(view, moov, 'trak', 'mdia', 'minf', 'stbl', 'stsd');
        const trex = find(view, moov, 'mvex', 'trex');
        // stsd 内先是 4 字节版本和 4 字节数量，之后是视频样本描述，其固定字段占 78 字节
        const entry = [...boxes(view, stsd.body + 8, stsd.end)][0];
        const children = [...boxes(view, entry.body + 78, entry.end)];
        const record = children.find((child) => child.type === 'avcC' || child.type === 'hvcC');
        const config = { codec: (/codecs="?([^",;]+)/.exec(mime) || [])[1] };
        if (record) {
            const bytes = new Uint8Array(view.buffer, view.byteOffset + record.body, record.end - record.body).slice();
            config.description = bytes;
            if (record.type === 'avcC') {
                // 切换画质后以实际的档次和级别为准
                config.codec = 'avc1.' + [1, 2, 3].map((i) => bytes[i].toString(16).padStart(2, '0')).join('');
            }
        }
        return {
            config,
            height: view.getUint16(entry.body + 26),
            timescale: view.getUint32(mdhd.body + (view.getUint8(mdhd.body) === 1 ? 20 : 12)),
            defaultDuration: trex ? view.getUint32(trex.body + 12) : 0,
            defaultSize: trex ? view.getUint32(trex.body + 16) : 0,
        };
    };

    /** 解析一个媒体分片（moof + mdat），得到每帧的位置和时间。B 站的分片都从关键帧开始 */
    const parseSegment = (view, moof, mdat, init, timeOffset) => {
        const traf = find(view, moof, 'traf');
        let duration = init.defaultDuration;
        let size = init.defaultSize;
        let position = mdat.body;
        let decodeTime = 0;
        let explicitBase = false;
        const samples = [];
        for (const box of boxes(view, traf.body, traf.end)) {
            const flags = view.getUint32(box.body) & 0xffffff;
            let p = box.body + 4;
            if (box.type === 'tfhd') {
                p += 4;
                explicitBase = (flags & 0x1) !== 0;
                if (flags & 0x1) p += 8;
                if (flags & 0x2) p += 4;
                if (flags & 0x8) { duration = view.getUint32(p); p += 4; }
                if (flags & 0x10) { size = view.getUint32(p); }
            } else if (box.type === 'tfdt') {
                decodeTime = view.getUint8(box.body) === 1 ? Number(view.getBigUint64(p)) : view.getUint32(p);
            } else if (box.type === 'trun') {
                const count = view.getUint32(p);
                p += 4;
                if (flags & 0x1) {
                    // 偏移相对 moof 起点；使用文件绝对偏移的数据无法换算，按 mdat 起点连续读取
                    if (!explicitBase) position = moof.start + view.getInt32(p);
                    p += 4;
                }
                if (flags & 0x4) p += 4;
                for (let i = 0; i < count; i++) {
                    let sampleDuration = duration;
                    let sampleSize = size;
                    let composition = 0;
                    if (flags & 0x100) { sampleDuration = view.getUint32(p); p += 4; }
                    if (flags & 0x200) { sampleSize = view.getUint32(p); p += 4; }
                    if (flags & 0x400) p += 4;
                    if (flags & 0x800) { composition = view.getInt32(p); p += 4; }
                    samples.push({ time: (decodeTime + composition) / init.timescale + timeOffset, offset: position, size: sampleSize });
                    decodeTime += sampleDuration;
                    position += sampleSize;
                }
            }
        }
        return { samples, start: samples[0].time, end: decodeTime / init.timescale + timeOffset };
    };

    // ===== 数据源：每个 MediaSource 一份 =====

    /** MediaSource → 数据源 */
    const streams = new WeakMap();
    /** blob 地址 → 数据源，据此找到播放器正在使用的那个 */
    const streamsByUrl = new Map();
    /** 视频 SourceBuffer → 解析状态 */
    const tracks = new WeakMap();

    const streamOf = (mediaSource) => {
        let stream = streams.get(mediaSource);
        if (!stream) {
            stream = { segments: [], initSerial: 0, identifiedSerial: 0, video: null };
            streams.set(mediaSource, stream);
        }
        return stream;
    };

    /** 接收播放器追加的一段数据。实测每次都是完整的 box，这里仍允许拆开追加 */
    const receive = (track, bytes, timeOffset) => {
        let data = bytes;
        if (track.tail) {
            data = new Uint8Array(track.tail.length + bytes.length);
            data.set(track.tail);
            data.set(bytes, track.tail.length);
        }
        const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
        const stream = track.stream;
        let consumed = 0;
        let moof = null;
        for (const box of boxes(view, 0, data.length)) {
            if (box.type === 'moof') {
                // 等 mdat 完整后一起处理
                moof = box;
                continue;
            }
            if (box.type === 'moov') {
                track.init = parseInit(view, box, track.mime);
                stream.initSerial++;
            } else if (box.type === 'mdat' && moof && track.init) {
                const segment = parseSegment(view, moof, box, track.init, timeOffset);
                segment.data = data;
                segment.init = track.init;
                segment.initSerial = stream.initSerial;
                // 同一位置重新追加（拖回、切换画质）时替换旧数据
                stream.segments = stream.segments.filter((old) => Math.abs(old.start - segment.start) > 0.1);
                stream.segments.push(segment);
            }
            moof = null;
            consumed = box.end;
        }
        track.tail = consumed < data.length ? data.slice(consumed) : null;
        trim(stream);
        pump();
    };

    /** 压缩数据超出上限时，丢弃离播放位置最远的分片 */
    const trim = (stream) => {
        const video = currentVideo();
        const now = video ? video.currentTime : 0;
        let total = stream.segments.reduce((sum, segment) => sum + segment.data.length, 0);
        while (total > MAX_BYTES && stream.segments.length > 1) {
            const farthest = stream.segments.reduce((a, b) => (Math.abs(a.start - now) > Math.abs(b.start - now) ? a : b));
            stream.segments.splice(stream.segments.indexOf(farthest), 1);
            total -= farthest.data.length;
        }
    };

    // ===== 拦截播放器 =====

    /** 执行旁路逻辑，出错时不影响播放器的调用 */
    const guard = (action) => {
        try {
            action();
        } catch (error) {
            fail('parse', error);
        }
    };

    const createObjectURL = URL.createObjectURL;
    URL.createObjectURL = function (object) {
        const url = createObjectURL.call(this, object);
        guard(() => {
            if (object instanceof MediaSource) {
                streamsByUrl.set(url, streamOf(object));
                const active = currentStream();
                for (const [oldUrl, old] of streamsByUrl) {
                    if (streamsByUrl.size <= MAX_STREAMS) break;
                    if (old !== active) streamsByUrl.delete(oldUrl);
                }
            }
        });
        return url;
    };

    const addSourceBuffer = MediaSource.prototype.addSourceBuffer;
    MediaSource.prototype.addSourceBuffer = function (mime) {
        const buffer = addSourceBuffer.call(this, mime);
        if (/^video\//i.test(mime)) {
            guard(() => tracks.set(buffer, { mime, stream: streamOf(this), init: null, tail: null }));
        }
        return buffer;
    };

    const appendBuffer = SourceBuffer.prototype.appendBuffer;
    SourceBuffer.prototype.appendBuffer = function (data) {
        const track = tracks.get(this);
        if (track) {
            // 播放器可能复用这块内存，先复制再交给播放器
            guard(() => receive(track, data instanceof ArrayBuffer
                ? new Uint8Array(data).slice()
                : new Uint8Array(data.buffer, data.byteOffset, data.byteLength).slice(), this.timestampOffset));
        }
        return appendBuffer.call(this, data);
    };

    const abort = SourceBuffer.prototype.abort;
    SourceBuffer.prototype.abort = function () {
        const track = tracks.get(this);
        if (track) track.tail = null;
        return abort.call(this);
    };

    const changeType = SourceBuffer.prototype.changeType;
    if (changeType) {
        SourceBuffer.prototype.changeType = function (mime) {
            const track = tracks.get(this);
            if (track) track.mime = mime;
            return changeType.call(this, mime);
        };
    }

    // ===== 当前视频 =====

    const site = () => (window.__bgiGuideSites || []).find((candidate) => candidate.name === 'bilibili');

    const currentVideo = () => {
        try {
            const video = site() && site().findVideo();
            return video instanceof HTMLVideoElement ? video : null;
        } catch (_) {
            return null;
        }
    };

    const currentStream = () => {
        const video = currentVideo();
        if (!video) return null;
        return (video.srcObject && streams.get(video.srcObject)) || streamsByUrl.get(video.src) || null;
    };

    /** 本页面的标识，刷新页面后与之前的视频区分开 */
    const documentId = Math.random().toString(36).slice(2, 10);
    let videoSerial = 0;
    /** 最近识别出的视频：id、网址标识、时长、数据源、已送出的分片 */
    let latest = null;

    /**
     * 确认数据源属于哪个视频，每收到一次初始化分片确认一次。
     * 不能只看网址：点击推荐视频后网址立即变化，但旧视频的数据还会继续到达。
     * 时长相同，且网址标识相同或数据源没换，视为同一个视频（切换画质、编码），保留已有路线
     */
    const identify = (stream) => {
        if (!stream || stream.initSerial === 0) return null;
        if (stream.identifiedSerial === stream.initSerial) return stream.video;
        const element = currentVideo();
        if (!element || element.readyState < 1 || !Number.isFinite(element.duration)) return null;

        let key = null;
        try {
            key = site().info().videoKey;
        } catch (_) {
            // 读不到标识时只按时长和数据源判断
        }
        const same = latest && Math.abs(latest.duration - element.duration) <= 0.5 && (latest.key === key || latest.stream === stream);
        if (!same) {
            latest = { id: `${documentId}:${++videoSerial}`, done: new Map() };
            // 换了视频：结束上一个视频的生成，并通知程序。视频信息读到后再补发
            stopGenerate();
            post({ type: 'routeVideo', videoId: latest.id });
            stream.segments = stream.segments.filter((segment) => segment.initSerial === stream.initSerial);
        }
        Object.assign(latest, { key, duration: element.duration, stream });
        stream.video = latest;
        stream.identifiedSerial = stream.initSerial;
        describe(latest);
        return latest;
    };

    /**
     * 读取视频信息并发给程序，用来查找和保存路线文件，每个视频一次。
     * 网址或页面数据还没更新时等下次再读；番剧等没有 BV 号的页面不发送，程序视为不支持
     */
    const describe = async (video) => {
        if (video.describing || video.detail !== undefined) return;
        video.describing = true;
        try {
            const information = site().info();
            if (!video.key || information.videoKey !== video.key) return;
            if (!information.bvid) {
                video.detail = null;
                return;
            }
            let part = information.part;
            if (!part) {
                // 页内跳转后页面自带的数据可能仍是上一个视频的，改为请求分 P 列表
                const response = await fetch(`https://api.bilibili.com/x/player/pagelist?bvid=${information.bvid}`);
                part = ((await response.json()).data || [])[information.page - 1];
            }
            // 时长对不上说明网址和正在播放的不是同一集，宁可不支持，也不能生成到别的视频上
            video.detail = part && part.cid && Math.abs(part.duration - video.duration) <= 2
                ? { bvid: information.bvid, page: information.page, cid: part.cid, title: information.title, author: information.author }
                : null;
            if (video.detail) {
                post({ type: 'routeVideo', videoId: video.id, duration: video.duration, ...video.detail });
            }
        } catch (_) {
            // 请求失败时下次再试，最多 3 次
            video.describeFailures = (video.describeFailures || 0) + 1;
            if (video.describeFailures >= 3) video.detail = null;
        } finally {
            video.describing = false;
        }
    };

    // ===== 解码：从播放位置开始往后，最后补播放位置之前的分片 =====

    /** 程序是否需要播放位置 */
    let tracking = false;
    /** 程序是否需要提前识别播放位置附近的画面 */
    let enabled = false;
    let pumping = false;
    /** 正在解码的分片，拖动进度条时可取消 */
    let decoding = null;
    /** 连续解码失败的分片数 */
    let failures = 0;

    const segmentKey = (segment) => Math.round(segment.start * 10);

    const pick = () => {
        const element = currentVideo();
        const stream = currentStream();
        const video = identify(stream);
        if (!element || !video) return null;
        const now = element.currentTime;
        // 排序值越小越先处理：当前及之后的分片按时间，之前的分片排在最后、离得近的优先
        const rank = (segment) => (segment.end > now ? segment.start : 1e9 + now - segment.start);
        const segment = stream.segments
            .filter((candidate) => candidate.end > now - BEHIND_SECONDS && !candidate.init.unsupported && !video.done.has(segmentKey(candidate)))
            .sort((a, b) => rank(a) - rank(b))[0];
        return segment ? { segment, stream, video } : null;
    };

    /** 离线生成的下一个分片 */
    const pickGenerated = () => (generating && !generating.error && generating.ready.length
        ? { segment: generating.ready[0], video: generating.video, job: generating }
        : null);

    /** 播放位置附近的优先，其次是离线生成的 */
    const next = () => (enabled ? pick() : null) || pickGenerated();

    const pump = async () => {
        if (pumping) return;
        pumping = true;
        try {
            for (let task = next(); task; task = next()) {
                try {
                    await decode(task);
                } catch (error) {
                    // 离线生成出错只结束生成，不影响实时识别
                    if (!task.job) throw error;
                    task.job.error = error;
                    signal();
                }
            }
        } catch (error) {
            fail('decode', error);
        } finally {
            pumping = false;
        }
    };

    /** 解码一个分片。stream 为播放器的数据源；离线生成的分片没有数据源，由 job 记录进度 */
    const decode = async ({ segment, stream, video, job }) => {
        const init = segment.init;
        if (init.supported === undefined) {
            init.supported = !!(window.VideoDecoder && (await VideoDecoder.isConfigSupported(init.config)).supported);
            if (!init.supported) {
                init.unsupported = true;
                if (job) throw new Error(`不支持的编码 ${init.config.codec}`);
                fail('codec', init.config.codec);
            }
        }
        if (!init.supported || (job && generating !== job)) return;

        let cancelled = false;
        let error = null;
        let lastBucket = -1;
        let held = 0;
        const copies = [];
        const decoder = new VideoDecoder({
            output: (frame) => {
                const time = frame.timestamp / 1e6;
                // 从分片开头起算，相邻分片的交界处不会多取一帧
                const bucket = Math.floor((time - segment.start) / SAMPLE_INTERVAL + 1e-6);
                if (cancelled || bucket === lastBucket) {
                    frame.close();
                    return;
                }
                lastBucket = bucket;
                held++;
                copies.push(send(frame, time, video.id, () => cancelled)
                    .catch((reason) => { error = error || reason; })
                    .finally(() => { held--; signal(); }));
            },
            error: (reason) => { error = reason; signal(); },
        });
        decoder.ondequeue = signal;
        decoding = { segment, job, cancel: () => { cancelled = true; signal(); } };
        try {
            decoder.configure(init.config);
            for (let i = 0; i < segment.samples.length; i++) {
                // 程序来不及处理时停下来等，不堆积解码后的画面
                while (!cancelled && !error && (decoder.decodeQueueSize >= 16 || held >= 2)) await nextSignal();
                if (cancelled || error) break;
                const sample = segment.samples[i];
                decoder.decode(new EncodedVideoChunk({
                    type: i === 0 ? 'key' : 'delta',
                    timestamp: Math.round(sample.time * 1e6),
                    data: segment.data.subarray(sample.offset, sample.offset + sample.size),
                }));
            }
            if (!cancelled && !error) await decoder.flush();
        } catch (reason) {
            error = error || reason;
        } finally {
            if (decoder.state !== 'closed') decoder.close();
        }
        await Promise.all(copies);
        decoding = null;
        // 取消的分片留着，轮到它时重新解码
        if (cancelled) return;

        video.done.set(segmentKey(segment), init.height);
        if (job) {
            job.ready.shift();
            job.finished++;
            job.failures = error ? job.failures + 1 : 0;
            if (job.failures >= 3) job.error = error;
            reportGenerate(job, 'running');
            signal();
            return;
        }
        stream.segments = stream.segments.filter((other) => other !== segment);
        failures = error ? failures + 1 : 0;
        if (failures >= 3) {
            init.unsupported = true;
            fail('decode', error);
        }
    };

    // ===== 离线生成：请求整个视频，逐个分片送入解码队列 =====

    /** 正在进行的生成，没有时为 null */
    let generating = null;

    /** 报告进度或结果。已取消的生成不再报告 */
    const reportGenerate = (job, state, reason) => {
        if (generating !== job) return;
        post({
            type: 'routeGenerate',
            videoId: job.video.id,
            state,
            finished: job.finished,
            total: job.total,
            height: job.source ? job.source.height : 0,
            lowQuality: !!job.source && job.source.id < 80,
            reason: String(reason || '').slice(0, 200),
        });
    };

    const stopGenerate = () => {
        const job = generating;
        if (!job) return;
        generating = null;
        job.abort.abort();
        if (decoding && decoding.job === job) decoding.cancel();
        signal();
    };

    /**
     * 开始生成。已经以相同或更高画质识别过的分片直接跳过，因此取消后再次开始会接着上次的进度
     */
    const startGenerate = async (videoId) => {
        stopGenerate();
        const video = latest;
        if (!video || video.id !== videoId || !video.detail) {
            post({ type: 'routeGenerate', videoId, state: 'failed', reason: '当前视频已经切换' });
            return;
        }
        const job = generating = { video, abort: new AbortController(), ready: [], finished: 0, total: 0, failures: 0, source: null, error: null };
        const stopped = () => job.error || generating !== job;
        try {
            job.source = await openSource(job);
            const init = await readInit(job);
            const items = await readIndex(job);
            job.total = items.length;
            job.finished = items.filter((item) => isDone(video, item.start, job.source.height)).length;
            reportGenerate(job, 'running');
            for (const item of items) {
                if (isDone(video, item.start, job.source.height)) continue;
                while (job.ready.length >= MAX_READY && !stopped()) await nextSignal();
                if (stopped()) break;
                const data = await download(job, item.offset, item.offset + item.size - 1);
                if (stopped()) break;
                job.ready.push(readSegment(data, init));
                pump();
            }
            while (job.ready.length && !stopped()) await nextSignal();
            if (job.error) throw job.error;
            // 分片的画面都已送出后才报告完成，程序据此等待识别结束
            reportGenerate(job, 'completed');
        } catch (error) {
            reportGenerate(job, 'failed', (error && error.message) || error);
        } finally {
            if (generating === job) generating = null;
        }
    };

    /** 分片是否已经以足够的画质识别过。索引与画面的时间可能差一个舍入单位 */
    const isDone = (video, start, height) => {
        const key = Math.round(start * 10);
        return [key - 1, key, key + 1].some((candidate) => video.done.get(candidate) >= height);
    };

    /**
     * 请求播放地址，选不超过 1080P 的最高画质，优先 AVC。
     * cid 必须是当前分 P 的，否则会得到另一集的视频，因此再核对一次时长
     */
    const openSource = async (job) => {
        const { bvid, cid } = job.video.detail;
        const response = await fetch(`https://api.bilibili.com/x/player/playurl?bvid=${bvid}&cid=${cid}&qn=80&fnval=4048&fourk=0`,
            { credentials: 'include', signal: withTimeout(job) });
        const { code, message, data } = await response.json();
        if (code !== 0 || !data || !data.dash) throw new Error(`读取播放地址失败：${code} ${message || ''}`);
        if (Math.abs(data.dash.duration - job.video.duration) > 2) throw new Error('播放地址与当前视频不一致');

        const codecRank = (codecs) => ['avc1', 'hev1', 'hvc1', 'av01'].indexOf(codecs.slice(0, 4));
        const candidates = data.dash.video.map((item) => ({
            id: item.id,
            codecs: item.codecs,
            height: item.height,
            shortSide: Math.min(item.width, item.height),
            urls: [item.baseUrl || item.base_url, ...(item.backupUrl || item.backup_url || [])],
            base: item.SegmentBase || item.segment_base,
        })).filter((item) => item.shortSide <= 1088 && codecRank(item.codecs) >= 0 && item.base)
            .sort((a, b) => b.shortSide - a.shortSide || codecRank(a.codecs) - codecRank(b.codecs) || a.id - b.id);
        for (const candidate of candidates) {
            // 重新获取地址时必须是同一路视频，分片的位置才对得上
            const usable = job.source
                ? candidate.id === job.source.id && candidate.codecs === job.source.codecs
                : !!window.VideoDecoder && (await VideoDecoder.isConfigSupported({ codec: candidate.codecs })).supported;
            if (usable) return candidate;
        }
        throw new Error('没有可以解码的视频流');
    };

    /** 取消生成或超时后中止请求 */
    const withTimeout = (job) => AbortSignal.any([job.abort.signal, AbortSignal.timeout(REQUEST_TIMEOUT)]);

    /** 下载一段字节，依次尝试各个地址；都失败时可能是地址过期，重新获取一次再试 */
    const download = async (job, start, end) => {
        for (let attempt = 0; ; attempt++) {
            let error = null;
            for (const url of job.source.urls) {
                try {
                    const response = await fetch(url, { headers: { Range: `bytes=${start}-${end}` }, signal: withTimeout(job) });
                    // 不支持分段的地址会返回整个文件，不能读取
                    if (response.status !== 206) throw new Error(`下载失败：${response.status}`);
                    const data = new Uint8Array(await response.arrayBuffer());
                    if (data.length !== end - start + 1) throw new Error('下载的数据不完整');
                    return data;
                } catch (reason) {
                    if (job.abort.signal.aborted) throw reason;
                    error = reason;
                }
            }
            if (attempt > 0) throw error;
            job.source = await openSource(job);
        }
    };

    /** 字节范围“开始-结束”转换为数值 */
    const parseRange = (text) => text.split('-').map(Number);

    const viewOf = (data) => new DataView(data.buffer, data.byteOffset, data.byteLength);

    /** 读取初始化分片 */
    const readInit = async (job) => {
        const { base, codecs } = job.source;
        const view = viewOf(await download(job, ...parseRange((base.Initialization || base.initialization))));
        const moov = [...boxes(view, 0, view.byteLength)].find((box) => box.type === 'moov');
        if (!moov) throw new Error('初始化分片中没有 moov');
        return parseInit(view, moov, `video/mp4; codecs="${codecs}"`);
    };

    /** 读取分片索引（sidx）：每个分片的开始时间和字节位置 */
    const readIndex = async (job) => {
        const { base } = job.source;
        const [start, end] = parseRange(base.indexRange || base.index_range);
        const view = viewOf(await download(job, start, end));
        const sidx = [...boxes(view, 0, view.byteLength)].find((box) => box.type === 'sidx');
        if (!sidx) throw new Error('没有找到分片索引');
        const isLong = view.getUint8(sidx.body) === 1;
        const timescale = view.getUint32(sidx.body + 8);
        // 版本 1 的开始时间和首个偏移为 8 字节
        let p = sidx.body + 12;
        const read = () => {
            const value = isLong ? Number(view.getBigUint64(p)) : view.getUint32(p);
            p += isLong ? 8 : 4;
            return value;
        };
        let time = read();
        let offset = start + sidx.end + read();
        const count = view.getUint16(p + 2);
        p += 4;
        const items = [];
        for (let i = 0; i < count; i++, p += 12) {
            const size = view.getUint32(p) & 0x7fffffff;
            items.push({ start: time / timescale, offset, size });
            offset += size;
            time += view.getUint32(p + 4);
        }
        return items;
    };

    /** 解析下载的分片，格式与播放器追加的相同 */
    const readSegment = (data, init) => {
        const view = viewOf(data);
        const children = [...boxes(view, 0, data.length)];
        const moof = children.find((box) => box.type === 'moof');
        const mdat = children.find((box) => box.type === 'mdat');
        if (!moof || !mdat) throw new Error('分片内容不完整');
        return Object.assign(parseSegment(view, moof, mdat, init, 0), { data, init });
    };

    // ===== 共享内存：程序分配，页面写入画面，程序读完后归还槽位 =====

    let shared = null;
    let requestedBytes = 0;

    const acquireSlot = async (bytes, isCancelled) => {
        while (!isCancelled()) {
            if (shared && shared.slotBytes >= bytes) {
                if (shared.free.length) return shared.free.pop();
            } else if (requestedBytes !== bytes) {
                requestedBytes = bytes;
                post({ type: 'routeBuffer', bytes });
            }
            await nextSignal();
        }
        return -1;
    };

    const send = async (frame, time, videoId, isCancelled) => {
        try {
            const { width, height } = frame.visibleRect;
            const bytes = width * height * 4;
            const slot = await acquireSlot(bytes, isCancelled);
            if (slot < 0) return;
            const target = shared;
            try {
                await frame.copyTo(new Uint8Array(target.buffer, slot * target.slotBytes, bytes), { format: 'BGRA', colorSpace: 'srgb' });
            } catch (error) {
                target.free.push(slot);
                throw error;
            }
            post({ type: 'routeFrame', buffer: target.id, slot, videoId, time, width, height });
        } finally {
            frame.close();
        }
    };

    webview.addEventListener('sharedbufferreceived', (event) => {
        const info = event.additionalData;
        if (!info || info.type !== 'routeBuffer') return;
        if (shared) webview.releaseBuffer(shared.buffer);
        shared = { id: info.id, buffer: event.getBuffer(), slotBytes: info.slotBytes, free: Array.from({ length: info.slotCount }, (_, i) => i) };
        requestedBytes = 0;
        signal();
    });

    webview.addEventListener('message', (event) => {
        const message = event.data;
        if (!message) return;
        if (message.type === 'routeSlot') {
            if (shared && shared.id === message.buffer) shared.free.push(message.slot);
            signal();
        } else if (message.type === 'routeCapture') {
            tracking = !!message.tracking;
            enabled = !!message.enabled;
            if (!enabled && decoding && !decoding.job) decoding.cancel();
            reportPlayhead();
            pump();
        } else if (message.type === 'routeGenerate') {
            if (message.enabled) {
                startGenerate(message.videoId);
            } else {
                stopGenerate();
            }
        }
    });

    // ===== 播放位置 =====

    /** 上报播放位置。带上视频标识，程序不会把新视频的位置用到旧路线上 */
    const reportPlayhead = () => {
        const element = currentVideo();
        if (!tracking || !element) return;
        const video = identify(currentStream());
        post({
            type: 'routePlayhead',
            videoId: video ? video.id : null,
            time: element.currentTime,
            paused: element.paused,
            rate: element.playbackRate,
        });
        if (video) sendAvatar(video);
    };

    /** 送出 UP 主头像，每个视频一次。失败时不重试，程序会用圆点代替 */
    const sendAvatar = async (video) => {
        if (video.avatarSent) return;
        try {
            const { videoKey, avatar } = site().info();
            // 点击推荐视频后网址先变，此时读到的不是正在播放的视频；页面数据还没更新时也等下一次
            if (!avatar || videoKey !== video.key) return;
            video.avatarSent = true;
            const url = `https://${avatar.replace(/^(https?:)?\/\//, '').replace(/@.*$/, '')}@${AVATAR_SIZE}w_${AVATAR_SIZE}h_1c.png`;
            const image = await createImageBitmap(await (await fetch(url, { credentials: 'omit' })).blob());
            const context = new OffscreenCanvas(AVATAR_SIZE, AVATAR_SIZE).getContext('2d');
            context.drawImage(image, 0, 0, AVATAR_SIZE, AVATAR_SIZE);
            const { data } = context.getImageData(0, 0, AVATAR_SIZE, AVATAR_SIZE);
            // RGBA → BGRA，程序直接按像素使用，不解码图片文件
            for (let i = 0; i < data.length; i += 4) [data[i], data[i + 2]] = [data[i + 2], data[i]];
            post({ type: 'routeAvatar', videoId: video.id, pixels: btoa(String.fromCharCode(...data)) });
        } catch (_) {
            // 头像只影响显示
        }
    };

    // 媒体事件不冒泡，在捕获阶段监听，播放器更换视频元素后仍然有效
    for (const name of ['seeking', 'seeked', 'play', 'playing', 'pause', 'ratechange', 'loadedmetadata']) {
        document.addEventListener(name, (event) => {
            const element = currentVideo();
            if (!tracking || event.target !== element) return;
            if (name === 'seeking' && enabled && decoding
                && !(decoding.segment.start <= element.currentTime && element.currentTime < decoding.segment.end)) {
                decoding.cancel();
            }
            reportPlayhead();
            pump();
        }, true);
    }
    setInterval(() => {
        // 跟跑未开启时也确认当前视频，离线生成要用
        const video = identify(currentStream());
        if (video) describe(video);
        reportPlayhead();
        if (enabled) pump();
    }, 1000);

    /** 上报错误，同一原因每个页面只上报一次 */
    const reported = new Set();
    const fail = (reason, detail) => {
        if (reported.has(reason)) return;
        reported.add(reason);
        post({ type: 'routeError', reason, detail: String((detail && detail.message) || detail || '').slice(0, 200) });
    };

    // 每个页面开始时告诉程序，程序回复是否需要画面
    post({ type: 'routeReady' });
})();
