/*
 * 云原神网页版视频流取帧，由 WebPageVideoBridge 注入页面。
 *
 * 从播放器的 WebRTC 视频轨道读取解码后的画面，写入程序分配的共享内存，不经过网页渲染和窗口截图。
 * 程序每次截图都会在共享内存里写下请求时间，有新请求时才复制画面，其余画面直接丢弃。
 * 共享内存的布局见 WebPageVideoFrames.cs，两边必须一致。
 */
(() => {
    'use strict';
    const webview = window.top === window ? window.chrome?.webview : null;
    if (!webview) return;

    const CHANNEL = 'bgi.video';
    /** 文件头中各字段的下标（Int32） */
    const REQUEST = 0;
    const SEQUENCE = 1;
    const SLOT_FIELDS = 4;
    /** 像素格式编号，与 VideoFrameFormat 一致 */
    const NV12 = 0;
    const I420 = 1;
    const BGRA = 2;
    /** 找不到视频或读取中断后，隔多久再试（毫秒） */
    const RETRY_MS = 200;
    /** 隔多久检查一次播放器是否换了视频轨道（毫秒） */
    const TRACK_CHECK_MS = 500;

    /** 当前的取帧会话，程序停止截图后为 null */
    let session = null;
    let lastError = '';

    const post = (message) => webview.postMessage({ channel: CHANNEL, ...message });
    const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

    /** 播放器正在使用的视频轨道 */
    const currentTrack = () => {
        for (const video of document.querySelectorAll('video')) {
            if (!(video.srcObject instanceof MediaStream)) continue;
            const track = video.srcObject.getVideoTracks().find((item) => item.readyState === 'live');
            if (track) return track;
        }
        return null;
    };

    /** 解码器给出的格式能否原样交给程序。其他格式和颜色由浏览器转成 BGRA，结果正确但更慢 */
    const nativeFormat = ({ format, colorSpace }) => {
        if (colorSpace?.matrix !== 'bt709' || colorSpace.fullRange) return BGRA;
        return format === 'NV12' ? NV12 : format === 'I420' ? I420 : BGRA;
    };

    /** 把一帧写入下一个槽位，返回这一帧满足的请求时间 */
    const writeFrame = async (current, frame) => {
        const { header, buffer, headerBytes, slotBytes, slotCount } = current;
        const { width, height } = frame.visibleRect;
        const format = nativeFormat(frame);
        const options = format === BGRA ? { format: 'BGRA', colorSpace: 'srgb' } : {};
        const bytes = frame.allocationSize(options);
        if (bytes > slotBytes) throw new Error(`画面过大：${width}×${height}`);

        const sequence = Atomics.load(header, SEQUENCE) + 1;
        const slot = sequence % slotCount;
        await frame.copyTo(new Uint8Array(buffer, headerBytes + slot * slotBytes, bytes), options);

        // 复制期间到达的请求也由这一帧满足。序号最后写，程序看到新序号时画面已经完整
        const served = Atomics.load(header, REQUEST);
        header.set([served, format, width, height], SLOT_FIELDS + slot * SLOT_FIELDS);
        Atomics.store(header, SEQUENCE, sequence);
        return served;
    };

    /** 持续读取一条轨道，直到停止截图或播放器换了轨道 */
    const pump = async (current, track) => {
        // 复制一条轨道，结束读取时不影响播放器
        const clone = track.clone();
        const reader = new MediaStreamTrackProcessor({ track: clone, maxBufferSize: 1 }).readable.getReader();
        const cancel = () => reader.cancel().catch(() => {});
        // 旧轨道可能不再出画面也不结束，读取会一直等待，因此定时检查
        const watcher = setInterval(() => {
            if (session !== current || currentTrack() !== track) cancel();
        }, TRACK_CHECK_MS);
        try {
            let served;
            while (session === current) {
                const { value: frame, done } = await reader.read();
                if (done) return;
                try {
                    if (Atomics.load(current.header, REQUEST) !== served) served = await writeFrame(current, frame);
                    lastError = '';
                } finally {
                    frame.close();
                }
            }
        } finally {
            clearInterval(watcher);
            cancel();
            clone.stop();
        }
    };

    const run = async (current) => {
        while (session === current) {
            try {
                const track = currentTrack();
                if (track) await pump(current, track);
            } catch (error) {
                // 同样的错误会不断重试，只报告一次
                const message = String(error?.message ?? error);
                if (message !== lastError) post({ type: 'error', message });
                lastError = message;
            }
            await sleep(RETRY_MS);
        }
        webview.releaseBuffer(current.buffer);
    };

    webview.addEventListener('sharedbufferreceived', (event) => {
        const info = event.additionalData;
        if (info?.channel !== CHANNEL) return;
        const buffer = event.getBuffer();
        session = { ...info, buffer, header: new Int32Array(buffer, 0, info.headerBytes / 4) };
        run(session);
    });

    webview.addEventListener('message', ({ data }) => {
        if (data?.channel === CHANNEL && data.type === 'stop') session = null;
    });

    // 页面重新加载后，正在截图的程序据此重新发送共享内存
    post({ type: 'ready' });
})();
