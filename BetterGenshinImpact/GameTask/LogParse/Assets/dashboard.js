const state = {
  payload: null,
  version: 0,
  drawerTarget: null,
  hasCookie: false,
  search: '',
  onlyFault: false,
  selectedGroupFilter: '',
  selectedDateFilter: '',
  groupOnlyFault: new Set(),
  chartMetric: 'mora',     // 'mora' | 'elite' | 'small'
  hasInitExpanded: false,
  expandedGroups: new Set(),
  sortState: new Map(),
  dailySort: { key: 'date', dir: 'desc' },
  prefs: {
    rangeValue: 'CurrentConfig',
    dayRangeValue: '7',
    hoeingStatsSwitch: false,
    faultStatsSwitch: true,
    mergerStatsSwitch: false,
    hoeingDelay: '0'
  }
};

const DONUT_PALETTE = ['#3b82f6', '#f59e0b', '#10b981', '#8b5cf6', '#ec4899', '#06b6d4', '#f97316', '#84cc16'];
const $ = (id) => document.getElementById(id);

function postHost(msg) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(msg);
  }
}

function showToast(message, level = 'success') {
  const el = document.createElement('div');
  el.className = `toast ${level}`;
  el.textContent = message;
  $('toastStack').appendChild(el);
  setTimeout(() => el.remove(), 3800);
}

function formatDuration(sec) {
  sec = Math.max(0, Number(sec) || 0);
  const h = Math.floor(sec / 3600);
  const m = Math.floor((sec % 3600) / 60);
  const s = sec % 60;
  let out = '';
  if (h > 0) out += `${h}小时`;
  if (m > 0 || h > 0) out += `${m}分`;
  if (s > 0 || (h === 0 && m === 0)) {
    out += Number.isInteger(s) ? `${s}秒` : `${s.toFixed(1)}秒`;
  }
  return out;
}

function escapeHtml(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function getCustomDayFromTimeStr(timeStr) {
  if (!timeStr || timeStr.length < 16) return '';
  const m = timeStr.match(/^(\d{4})-(\d{2})-(\d{2}) (\d{2}):(\d{2})/);
  if (!m) return timeStr.slice(0, 10);
  const dt = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]), Number(m[4]), Number(m[5]));
  dt.setHours(dt.getHours() - 4);
  const y = dt.getFullYear();
  const mo = String(dt.getMonth() + 1).padStart(2, '0');
  const d = String(dt.getDate()).padStart(2, '0');
  return `${y}-${mo}-${d}`;
}

function collectPrefsFromUI() {
  state.prefs = {
    rangeValue: $('selRange').value,
    dayRangeValue: $('selDays').value,
    mergerStatsSwitch: $('chkMerge').checked,
    faultStatsSwitch: $('chkFault').checked,
    hoeingStatsSwitch: $('chkHoeing').checked,
    hoeingDelay: String(Math.max(-60, Math.min(60, parseInt($('numDelay').value, 10) || 0)))
  };
  return state.prefs;
}

function applyPrefsToUI(prefs) {
  if (!prefs) return;
  state.prefs = { ...state.prefs, ...prefs };
  $('selRange').value = state.prefs.rangeValue || 'CurrentConfig';
  $('selDays').value = state.prefs.dayRangeValue || '7';
  $('chkMerge').checked = !!state.prefs.mergerStatsSwitch;
  $('chkFault').checked = !!state.prefs.faultStatsSwitch;
  $('chkHoeing').checked = !!state.prefs.hoeingStatsSwitch;
  $('numDelay').value = state.prefs.hoeingDelay || '0';
}

function requestQuery() {
  if (!state.payload?.prefs) return;
  $('perfBadge').textContent = '解析中...';
  postHost({ type: 'query', version: ++state.version, prefs: collectPrefsFromUI() });
}

function renderAll() {
  const p = state.payload;
  if (!p) return;

  $('perfBadge').textContent = `解析 ${p.parseElapsedMs} ms · ${p.scannedFileCount} 个日志`;
  if (p.accountLabel) {
    $('accountBadge').textContent = p.accountLabel;
    $('accountBadge').classList.remove('hidden');
  } else {
    $('accountBadge').classList.add('hidden');
  }

  renderKpis(p);
  renderDailyChart(p);
  renderDurationDonut(p);
  renderTopPicks(p);
  renderDailyTable(p);
  renderGroupControls(p);
  renderGroups(p);
}

function renderKpis(p) {
  const k = p.kpi || {};
  const successRate = k.taskCount > 0
    ? (((k.taskCount - k.faultTaskCount) / k.taskCount) * 100).toFixed(1) + '%'
    : '-';

  const cards = [
    {
      label: '配置组执行次数',
      value: k.groupCount ?? 0,
      sub: `总耗时 ${formatDuration(k.totalDurationSeconds)}`,
      accent: 'var(--primary)',
      soft: 'var(--primary-soft)',
      icon: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="3" y="4" width="18" height="6" rx="2"/><rect x="3" y="14" width="18" height="6" rx="2"/></svg>`
    },
    {
      label: '任务总数 / 成功率',
      value: `${k.taskCount ?? 0} / ${successRate}`,
      sub: k.faultTaskCount > 0 ? `异常任务 ${k.faultTaskCount} 个` : '全部正常完成',
      accent: k.faultTaskCount > 0 ? 'var(--ok)' : 'var(--ok)',
      soft: 'var(--ok-soft)',
      icon: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M20 6L9 17l-5-5"/></svg>`
    },
    {
      label: '累计交互与拾取',
      value: (k.totalPickCount ?? 0).toLocaleString(),
      sub: `涵盖 ${p.topPicks?.length ?? 0}+ 种物品`,
      accent: 'var(--purple)',
      soft: 'var(--purple-soft)',
      icon: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 2l3 7h7l-5.5 4.5L18 21l-6-4-6 4 1.5-7.5L2 9h7z"/></svg>`
    }
  ];

  if (p.hasMiyousheData) {
    cards.push({
      label: '总锄地摩拉',
      value: (k.totalMonsterMora ?? 0).toLocaleString(),
      sub: `精英额度 ${k.totalEliteGameCount ?? 0} · 小怪 ${k.totalSmallCount ?? 0}`,
      accent: 'var(--mora)',
      soft: 'var(--mora-soft)',
      isMora: true,
      icon: `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="9"/><path d="M12 7v10M9 10h6M9 14h6"/></svg>`
    });
  }

  $('kpiGrid').innerHTML = cards.map(c => `
    <div class="kpi-card" style="--kpi-accent:${c.accent};--kpi-soft:${c.soft}">
      <div class="kpi-top">
        <span class="kpi-label">${escapeHtml(c.label)}</span>
        <span class="kpi-icon">${c.icon}</span>
      </div>
      <div class="kpi-value ${c.isMora ? 'mora-color' : ''}">${escapeHtml(c.value)}</div>
      <div class="kpi-sub">${escapeHtml(c.sub)}</div>
    </div>
  `).join('');
}

function renderDailyChart(p) {
  if (!p) return;
  const card = $('dailyChartCard');
  if (!p.hasMiyousheData || !p.dailyMora || p.dailyMora.length === 0) {
    card.classList.add('hidden');
    return;
  }

  card.classList.remove('hidden');
  const rows = [...p.dailyMora].slice(0, 14).reverse();

  const metricCfg = {
    mora: { title: '按日锄地摩拉趋势', key: 'totalMonsterMora', cap: 0, grad: 'url(#gradMora)', fmt: v => v >= 1000 ? `${(v / 1000).toFixed(1)}k` : String(v) },
    elite: { title: '按日精英怪上限趋势', key: 'eliteGameCount', cap: 400, grad: 'url(#gradBlue)', fmt: v => String(v) },
    small: { title: '按日普通小怪趋势', key: 'smallCount', cap: 2000, grad: 'url(#gradBlue)', fmt: v => String(v) }
  }[state.chartMetric];

  const avgVal = rows.reduce((acc, r) => acc + (r[metricCfg.key] || 0), 0) / Math.max(1, rows.length);
  $('dailyChartTitle').textContent = metricCfg.title;
  $('dailyChartSub').textContent = `最近 ${rows.length} 天 · 均值 ${metricCfg.fmt(Math.round(avgVal))} · 点击柱子按日筛选`;

  const rawMax = Math.max(1, ...rows.map(r => r[metricCfg.key] || 0));
  const maxVal = metricCfg.cap > 0 ? Math.max(rawMax, metricCfg.cap) : rawMax;

  const w = Math.max(460, rows.length * 46 + 24);
  const h = 166;
  const padB = 26;
  const padT = 22;
  const plotH = h - padB - padT;
  const barW = 24;

  const defsSvg = `
    <defs>
      <linearGradient id="gradMora" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0%" stop-color="#f59e0b" />
        <stop offset="100%" stop-color="#d97706" stop-opacity="0.72" />
      </linearGradient>
      <linearGradient id="gradBlue" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0%" stop-color="#60a5fa" />
        <stop offset="100%" stop-color="#2563eb" stop-opacity="0.75" />
      </linearGradient>
      <linearGradient id="gradOk" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0%" stop-color="#34d399" />
        <stop offset="100%" stop-color="#059669" stop-opacity="0.8" />
      </linearGradient>
    </defs>
  `;

  let refLinesSvg = '';
  if (avgVal > 0) {
    const avgY = h - padB - (avgVal / maxVal) * plotH;
    refLinesSvg += `
      <line x1="10" y1="${avgY}" x2="${w - 10}" y2="${avgY}" stroke="var(--muted)" stroke-width="1" stroke-dasharray="3 3" opacity="0.5" />
      <text x="12" y="${avgY - 4}" text-anchor="start" font-size="10" fill="var(--muted)">均值 ${metricCfg.fmt(Math.round(avgVal))}</text>
    `;
  }

  if (metricCfg.cap > 0) {
    const capY = h - padB - (metricCfg.cap / maxVal) * plotH;
    refLinesSvg += `
      <line x1="10" y1="${capY}" x2="${w - 10}" y2="${capY}" stroke="var(--danger)" stroke-width="1.2" stroke-dasharray="4 3" opacity="0.72" />
      <text x="${w - 12}" y="${capY - 4}" text-anchor="end" font-size="10" fill="var(--danger)">上限 ${metricCfg.cap}</text>
    `;
  }

  const bars = rows.map((r, i) => {
    const val = r[metricCfg.key] || 0;
    const x = 16 + i * 44;
    const bh = Math.max(3, (val / maxVal) * plotH);
    const y = h - padB - bh;
    const label = r.date.slice(5);
    const isSelected = state.selectedDateFilter === r.date;
    const isCapHit = metricCfg.cap > 0 && val >= metricCfg.cap;

    let fill;
    if (isSelected) fill = 'var(--warn)';
    else if (isCapHit) fill = 'url(#gradOk)';
    else fill = metricCfg.grad;

    const opacity = state.selectedDateFilter && !isSelected ? '0.32' : '0.94';

    return `
      <g class="chart-bar" data-idx="${i}" data-date="${escapeHtml(r.date)}" tabindex="0" role="button"
         aria-label="${escapeHtml(r.date)}，${metricCfg.title} ${val}，按日筛选" aria-pressed="${isSelected}">
        <rect x="${x}" y="${y}" width="${barW}" height="${bh}" rx="5" fill="${fill}" opacity="${opacity}"></rect>
        <text x="${x + barW / 2}" y="${y - 5}" text-anchor="middle" font-size="10" fill="var(--muted)">${metricCfg.fmt(val)}</text>
        <text x="${x + barW / 2}" y="${h - 8}" text-anchor="middle" font-size="10" fill="${isSelected ? 'var(--primary)' : 'var(--muted)'}" font-weight="${isSelected ? '700' : '400'}">${escapeHtml(label)}</text>
      </g>
    `;
  }).join('');

  $('dailyChart').innerHTML = `<svg width="${w}" height="${h}" viewBox="0 0 ${w} ${h}">${defsSvg}${refLinesSvg}${bars}</svg>`;

  const tooltip = $('chartTooltip');
  $('dailyChart').querySelectorAll('.chart-bar').forEach(el => {
    const idx = parseInt(el.getAttribute('data-idx'), 10);
    const r = rows[idx];

    el.addEventListener('mouseenter', (ev) => {
      const pct = Math.min(100, Math.round((r.eliteGameCount / 400) * 100));
      tooltip.innerHTML = `
        <div class="tt-date">${escapeHtml(r.date)}</div>
        <div class="tt-row"><span class="muted">锄地摩拉</span><b class="text-mora">${r.totalMonsterMora.toLocaleString()}</b></div>
        <div class="tt-row"><span class="muted">精英上限</span><b>${r.eliteGameCount} / 400 (${pct}%)</b></div>
        <div class="tt-bar-track"><div class="tt-bar-fill" style="width:${pct}%"></div></div>
        <div class="tt-row"><span class="muted">普通小怪</span><span>${r.smallCount} / 2000</span></div>
        ${r.emergencyBonus ? `<div class="tt-row"><span class="muted">突发事件</span><span>${escapeHtml(r.emergencyBonus)}</span></div>` : ''}
        ${r.chestReward ? `<div class="tt-row"><span class="muted">宝箱奖励</span><span>${escapeHtml(r.chestReward)}</span></div>` : ''}
      `;
      tooltip.classList.remove('hidden');
      positionTooltip(ev);
    });

    el.addEventListener('mousemove', positionTooltip);
    el.addEventListener('mouseleave', () => tooltip.classList.add('hidden'));

    const toggleDate = () => {
      const date = el.getAttribute('data-date') || '';
      state.selectedDateFilter = state.selectedDateFilter === date ? '' : date;
      tooltip.classList.add('hidden');
      renderDailyChart(state.payload);
      renderGroupControls(state.payload);
      renderGroups(state.payload);
    };
    el.addEventListener('click', toggleDate);
    el.addEventListener('keydown', (event) => {
      if (event.key !== 'Enter' && event.key !== ' ') return;
      event.preventDefault();
      if (event.repeat) return;
      toggleDate();
      // 重绘会替换柱子，键盘焦点应回到同一天。
      $('dailyChart').querySelector(`[data-idx="${idx}"]`)?.focus();
    });
  });
}

function positionTooltip(ev) {
  const tt = $('chartTooltip');
  const pad = 14;
  let x = ev.clientX + pad;
  let y = ev.clientY + pad;
  if (x + 210 > window.innerWidth) x = ev.clientX - 210;
  if (y + 150 > window.innerHeight) y = ev.clientY - 150;
  tt.style.left = `${x}px`;
  tt.style.top = `${y}px`;
}

function renderTopPicks(p) {
  if (!p) return;
  const list = p.topPicks || [];
  if (list.length === 0) {
    $('topPicksList').innerHTML = '<span class="muted">暂无拾取记录</span>';
    return;
  }

  const maxCnt = Math.max(1, list[0].count || 1);
  $('topPicksList').innerHTML = list.map(item => {
    const pct = Math.max(6, Math.round((item.count / maxCnt) * 100));
    const active = state.search === item.name.toLowerCase();
    return `
      <div class="pick-rank-item ${active ? 'active' : ''}" data-pick="${escapeHtml(item.name)}" title="${escapeHtml(item.name)}: ${item.count}">
        <div class="pick-rank-bg" style="width:${pct}%"></div>
        <span class="pick-rank-name">${escapeHtml(item.name)}</span>
        <span class="pick-rank-cnt">${item.count}</span>
      </div>
    `;
  }).join('');

  $('topPicksList').querySelectorAll('.pick-rank-item').forEach(el => {
    el.addEventListener('click', () => {
      const name = el.getAttribute('data-pick') || '';
      $('txtSearch').value = state.search === name.toLowerCase() ? '' : name;
      state.search = $('txtSearch').value.trim().toLowerCase();
      renderTopPicks(state.payload);
      renderGroups(state.payload);
    });
  });
}

function renderDurationDonut(p) {
  const groups = p.groups || [];
  const wrap = $('durationDonutWrap');
  if (groups.length === 0) {
    wrap.innerHTML = '<span class="muted">暂无耗时数据</span>';
    return;
  }

  const map = new Map();
  let total = 0;
  for (const g of groups) {
    const sec = Math.max(0, Number(g.durationSeconds) || 0);
    map.set(g.name, (map.get(g.name) || 0) + sec);
    total += sec;
  }

  if (total <= 0) {
    wrap.innerHTML = '<span class="muted">总耗时为 0 秒</span>';
    return;
  }

  const items = [...map.entries()]
    .map(([name, sec]) => ({ name, sec, pct: (sec / total) * 100 }))
    .sort((a, b) => b.sec - a.sec);

  const r = 52;
  const c = 2 * Math.PI * r;
  let offset = 0;
  const segments = items.map((it, i) => {
    const len = (it.sec / total) * c;
    const color = DONUT_PALETTE[i % DONUT_PALETTE.length];
    const seg = `<circle cx="70" cy="70" r="${r}" fill="none" stroke="${color}" stroke-width="18" stroke-dasharray="${len} ${c - len}" stroke-dashoffset="${-offset}" transform="rotate(-90 70 70)"><title>${escapeHtml(it.name)}: ${formatDuration(it.sec)} (${it.pct.toFixed(1)}%)</title></circle>`;
    offset += len;
    return seg;
  }).join('');

  const svg = `
    <svg width="140" height="140" viewBox="0 0 140 140">
      <circle cx="70" cy="70" r="${r}" fill="none" stroke="var(--border)" stroke-width="18" opacity="0.35"></circle>
      ${segments}
      <text x="70" y="66" text-anchor="middle" font-size="11" fill="var(--muted)">总耗时</text>
      <text x="70" y="83" text-anchor="middle" font-size="12.5" font-weight="700" fill="var(--text)">${formatDuration(total)}</text>
    </svg>
  `;

  const legend = items.map((it, i) => {
    const color = DONUT_PALETTE[i % DONUT_PALETTE.length];
    const active = state.selectedGroupFilter === it.name;
    return `
      <div class="donut-legend-item ${active ? 'active' : ''}" data-gname="${escapeHtml(it.name)}">
        <span class="donut-label"><span class="donut-dot" style="background:${color}"></span>${escapeHtml(it.name)}</span>
        <span class="muted">${formatDuration(it.sec)} · <b>${it.pct.toFixed(1)}%</b></span>
      </div>
    `;
  }).join('');

  wrap.innerHTML = `${svg}<div class="donut-legend">${legend}</div>`;

  wrap.querySelectorAll('.donut-legend-item').forEach(el => {
    el.addEventListener('click', () => {
      const name = el.getAttribute('data-gname') || '';
      state.selectedGroupFilter = state.selectedGroupFilter === name ? '' : name;
      renderDurationDonut(state.payload);
      renderGroupControls(state.payload);
      renderGroups(state.payload);
    });
  });
}

function renderDailyTable(p) {
  if (!p) return;
  const sec = $('dailyTableSection');
  if (!p.hasMiyousheData || !p.dailyMora || p.dailyMora.length === 0) {
    sec.classList.add('hidden');
    return;
  }

  sec.classList.remove('hidden');
  $('dailyCountBadge').textContent = `${p.dailyMora.length} 天`;

  const { key, dir } = state.dailySort;
  const rows = [...p.dailyMora].sort((a, b) => {
    const va = a[key] ?? '';
    const vb = b[key] ?? '';
    const cmp = typeof va === 'number' ? va - vb : String(va).localeCompare(String(vb));
    return dir === 'asc' ? cmp : -cmp;
  });

  $('dailyTbody').innerHTML = rows.map(r => `
    <tr>
      <td>${escapeHtml(r.date)}</td>
      <td class="num-col">${r.smallCount || ''}</td>
      <td>${escapeHtml(r.smallDetails)}</td>
      <td>${escapeHtml(r.lastSmallTime)}</td>
      <td class="num-col">${r.eliteGameCount || ''}</td>
      <td>${escapeHtml(r.eliteDetails)}</td>
      <td>${escapeHtml(r.lastEliteTime)}</td>
      <td class="num-col text-mora">${r.totalMonsterMora.toLocaleString()}</td>
      <td>${escapeHtml(r.emergencyBonus)}</td>
      <td>${escapeHtml(r.chestReward)}</td>
    </tr>
  `).join('');
}

function renderGroupControls(p) {
  if (!p) return;
  const groups = p.groups || [];
  const bar = $('groupControls');
  if (groups.length === 0) {
    bar.classList.add('hidden');
    return;
  }
  bar.classList.remove('hidden');

  const pill = $('activeDatePill');
  if (state.selectedDateFilter) {
    pill.textContent = `日期筛选: ${state.selectedDateFilter} ✕`;
    pill.classList.remove('hidden');
  } else {
    pill.classList.add('hidden');
  }

  const uniqueNames = [...new Set(groups.map(g => g.name))];
  if (uniqueNames.length <= 1) {
    $('groupQuickChips').innerHTML = '';
    return;
  }

  $('groupQuickChips').innerHTML = uniqueNames.map(name => `
    <span class="pick-chip ${state.selectedGroupFilter === name ? 'active' : ''}" data-gname="${escapeHtml(name)}">
      ${escapeHtml(name)}
    </span>
  `).join('');

  $('groupQuickChips').querySelectorAll('.pick-chip').forEach(el => {
    el.addEventListener('click', () => {
      const name = el.getAttribute('data-gname') || '';
      state.selectedGroupFilter = state.selectedGroupFilter === name ? '' : name;
      renderDurationDonut(state.payload);
      renderGroupControls(state.payload);
      renderGroups(state.payload);
    });
  });
}

function filterTasks(group, groupIdx) {
  const q = state.search;
  const onlyFault = state.onlyFault || state.groupOnlyFault.has(groupIdx);
  return (group.tasks || []).filter(t => {
    if (onlyFault && !t.hasFault) return false;
    if (!q) return true;
    if (group.name.toLowerCase().includes(q)) return true;
    if (t.name.toLowerCase().includes(q)) return true;
    return (t.picks || []).some(pk => pk.name.toLowerCase().includes(q));
  });
}

function renderGroups(p) {
  if (!p) return;
  const container = $('groupsContainer');
  const groups = p.groups || [];
  if (groups.length === 0) {
    container.innerHTML = '<div class="empty-state">当前筛选条件下暂无日志记录（可尝试切换「所有配置组」或扩大天数范围）</div>';
    return;
  }

  if (!state.hasInitExpanded) {
    groups.slice(0, 2).forEach((_, idx) => state.expandedGroups.add(idx));
    state.hasInitExpanded = true;
  }

  container.innerHTML = '';
  const showFaultCols = state.prefs.faultStatsSwitch;
  const showMoraCols = p.hasMiyousheData;

  groups.forEach((group, groupIdx) => {
    if (state.selectedGroupFilter && group.name !== state.selectedGroupFilter) return;
    if (state.selectedDateFilter && getCustomDayFromTimeStr(group.startTime) !== state.selectedDateFilter) return;

    const tasks = filterTasks(group, groupIdx);
    if (tasks.length === 0 && (state.search || state.onlyFault)) return;

    const isOpen = state.expandedGroups.has(groupIdx);
    const isLocalFaultOnly = state.groupOnlyFault.has(groupIdx);
    const card = document.createElement('div');
    card.className = 'group-card';

    const faultBadge = group.faultTaskCount > 0
      ? `<span class="badge badge-danger badge-clickable" data-fault-toggle="${groupIdx}" title="点击仅看本组异常任务">${isLocalFaultOnly ? '仅异常中 · ' : ''}异常 ${group.faultTaskCount}</span>`
      : `<span class="badge badge-perf">正常</span>`;

    const moraBadge = showMoraCols && group.monsterMora > 0
      ? `<span class="badge badge-warn">摩拉 ${group.monsterMora.toLocaleString()} · 精英 ${group.eliteGameCount} · ${group.moraPerSec}/s</span>`
      : '';

    const head = document.createElement('div');
    head.className = 'group-head';
    head.innerHTML = `
      <div class="group-title">
        <span>${isOpen ? '▾' : '▸'}</span>
        <span>${escapeHtml(group.name)}</span>
        ${faultBadge}
        ${moraBadge}
      </div>
      <div class="group-meta">
        <span>${escapeHtml(group.startTime)} ~ ${escapeHtml(group.endTime)}</span>
        <span>耗时 ${formatDuration(group.durationSeconds)}</span>
        <span>${tasks.length} 个任务</span>
      </div>
    `;

    head.addEventListener('click', (e) => {
      const faultBtn = e.target.closest('[data-fault-toggle]');
      if (faultBtn) {
        e.stopPropagation();
        if (state.groupOnlyFault.has(groupIdx)) state.groupOnlyFault.delete(groupIdx);
        else {
          state.groupOnlyFault.add(groupIdx);
          state.expandedGroups.add(groupIdx);
        }
        renderGroups(p);
        return;
      }

      if (state.expandedGroups.has(groupIdx)) state.expandedGroups.delete(groupIdx);
      else state.expandedGroups.add(groupIdx);
      renderGroups(p);
    });
    card.appendChild(head);

    if (isOpen) {
      const picksSummary = (group.picks || []).slice(0, 12).map(x => `${x.name}(${x.count})`).join('、');
      if (picksSummary) {
        const bar = document.createElement('div');
        bar.className = 'group-summary-bar';
        bar.innerHTML = `<span><b>组拾取汇总：</b>${escapeHtml(picksSummary)}${group.picks.length > 12 ? ` 等 ${group.picks.length} 种` : ''}</span>`;
        card.appendChild(bar);
      }

      card.appendChild(buildVirtualTable(groupIdx, tasks, showFaultCols, showMoraCols));
    }

    container.appendChild(card);
  });

  if (!container.children.length) {
    container.innerHTML = '<div class="empty-state">没有匹配当前筛选条件的配置组或任务</div>';
  }
}

function openTaskDrawer(task, preferErrorLine) {
  const targetLine = (preferErrorLine && task.firstErrorLineNumber > 0)
    ? task.firstErrorLineNumber
    : task.startLineNumber;

  const fileName = preferErrorLine && task.firstErrorLineNumber > 0
    ? task.firstErrorFileName || task.sourceFileName : task.sourceFileName;
  state.drawerTarget = { fileName, targetLine };
  $('drawerTitle').textContent = task.name;
  $('drawerSub').textContent = `${fileName || task.sourceFileDate || ''} · ${preferErrorLine && task.firstErrorLineNumber > 0 ? '精准报错行' : '任务起始行'} L${targetLine} · 耗时 ${formatDuration(task.durationSeconds)}`;

  const summaryParts = [];
  if (task.monsterMora > 0 || task.eliteGameCount > 0 || task.smallCount > 0) {
    summaryParts.push(`
      <div>
        <div class="drawer-section-title">锄地收益明细</div>
        <div>摩拉 <b class="text-mora">${task.monsterMora.toLocaleString()}</b> (${task.moraPerSec}/s) · 精英额度 <b>${task.eliteGameCount}</b> ${task.eliteDetails ? `(${escapeHtml(task.eliteDetails)})` : ''} · 小怪 <b>${task.smallCount}</b> ${task.smallDetails ? `(${escapeHtml(task.smallDetails)})` : ''}</div>
      </div>
    `);
  }

  if (task.picks && task.picks.length > 0) {
    const chips = task.picks.map(p => `<span class="pick-chip">${escapeHtml(p.name)} <span class="cnt">${p.count}</span></span>`).join('');
    summaryParts.push(`
      <div>
        <div class="drawer-section-title">完整拾取物 (${task.picks.length} 种)</div>
        <div class="pick-cloud">${chips}</div>
      </div>
    `);
  }

  if (task.errorSnippets && task.errorSnippets.length > 0) {
    const errs = task.errorSnippets.map(s => `<div class="text-danger">${escapeHtml(s)}</div>`).join('');
    summaryParts.push(`
      <div>
        <div class="drawer-section-title">异常摘要</div>
        ${errs}
      </div>
    `);
  }

  if (summaryParts.length > 0) {
    $('drawerSummary').innerHTML = summaryParts.join('');
    $('drawerSummary').classList.remove('hidden');
  } else {
    $('drawerSummary').classList.add('hidden');
  }

  $('drawerBody').innerHTML = '<div class="muted">正在读取原始日志上下文...</div>';
  $('drawerBackdrop').classList.remove('hidden');
  $('drawer').classList.remove('hidden');

  if ($('reportData')) {
    $('drawerBody').textContent = '原始日志上下文可在应用看板中查看';
  } else if (targetLine > 0 && task.sourceFileDate) {
    postHost({ type: 'getErrorContext', fileDate: task.sourceFileDate, fileName, lineNumber: targetLine });
  } else {
    $('drawerBody').innerHTML = '<div class="muted">该任务无原始日志行号记录</div>';
  }
}

function closeDrawer() {
  state.drawerTarget = null;
  $('drawer').classList.add('hidden');
  $('drawerBackdrop').classList.add('hidden');
}

function buildVirtualTable(groupIdx, rawTasks, showFaultCols, showMoraCols) {
  const sortInfo = state.sortState.get(groupIdx);
  const tasks = [...rawTasks];
  if (sortInfo) {
    tasks.sort((a, b) => {
      const va = a[sortInfo.key] ?? '';
      const vb = b[sortInfo.key] ?? '';
      const cmp = typeof va === 'number' ? va - vb : String(va).localeCompare(String(vb), 'zh-CN');
      return sortInfo.dir === 'asc' ? cmp : -cmp;
    });
  }

  const cols = [
    { key: 'name', label: '任务名称' },
    { key: 'startTime', label: '开始时间' },
    { key: 'durationSeconds', label: '耗时', num: true }
  ];
  if (showFaultCols) {
    cols.push(
      { key: 'reviveCount', label: '复活', num: true },
      { key: 'retryCount', label: '重试', num: true },
      { key: 'stuckCount', label: '卡死', num: true },
      { key: 'battleTimeoutCount', label: '超时', num: true },
      { key: 'teleportFailCount', label: '传失', num: true },
      { key: 'errCount', label: '异常', num: true }
    );
  }
  if (showMoraCols) {
    cols.push(
      { key: 'smallCount', label: '小怪', num: true },
      { key: 'eliteGameCount', label: '精英', num: true },
      { key: 'monsterMora', label: '摩拉', num: true },
      { key: 'moraPerSec', label: '摩拉/s', num: true }
    );
  }
  cols.push({ key: null, label: '拾取物（点击看全量）' }, { key: null, label: '诊断' });

  const scrollWrap = document.createElement('div');
  scrollWrap.className = 'table-scroll';

  const table = document.createElement('table');
  table.className = 'data-table';

  const thead = document.createElement('thead');
  const trHead = document.createElement('tr');
  cols.forEach(col => {
    const th = document.createElement('th');
    th.textContent = col.label;
    if (col.num) th.classList.add('num-col');
    if (col.key) {
      if (sortInfo && sortInfo.key === col.key) {
        th.classList.add(sortInfo.dir === 'asc' ? 'sort-asc' : 'sort-desc');
      }
      th.addEventListener('click', () => {
        const nextDir = sortInfo && sortInfo.key === col.key && sortInfo.dir === 'asc' ? 'desc' : 'asc';
        state.sortState.set(groupIdx, { key: col.key, dir: nextDir });
        renderGroups(state.payload);
      });
    }
    trHead.appendChild(th);
  });
  thead.appendChild(trHead);
  table.appendChild(thead);

  const tbody = document.createElement('tbody');
  table.appendChild(tbody);
  scrollWrap.appendChild(table);

  const ROW_H = 34;
  table.classList.add("task-table");
  const USE_VIRTUAL = tasks.length > 80;

  function renderSlice() {
    let start = 0;
    let end = tasks.length;
    let topPad = 0;
    let bottomPad = 0;

    if (USE_VIRTUAL) {
      const scrollTop = Math.max(0, scrollWrap.scrollTop - thead.offsetHeight);
      const viewH = scrollWrap.clientHeight || 420;
      start = Math.min(tasks.length - 1, Math.max(0, Math.floor(scrollTop / ROW_H) - 10));
      end = Math.min(tasks.length, Math.ceil((scrollTop + viewH) / ROW_H) + 12);
      topPad = start * ROW_H;
      bottomPad = Math.max(0, (tasks.length - end) * ROW_H);
    }

    const htmlParts = [];
    if (topPad > 0) {
      htmlParts.push(`<tr class="spacer" aria-hidden="true" style="height:${topPad}px"><td colspan="${cols.length}"></td></tr>`);
    }

    for (let i = start; i < end; i++) {
      const t = tasks[i];
      const picksStr = (t.picks || []).map(x => `${x.name}(${x.count})`).join(', ');
      const nameClass = showFaultCols && !t.pathingSuccessEnd ? 'text-danger' : '';
      const timeClass = t.isMerger ? 'text-merged' : '';

      const faultHtml = showFaultCols
        ? `<td class="num-col">${fmtNum(t.reviveCount)}</td><td class="num-col">${fmtNum(t.retryCount)}</td><td class="num-col">${fmtNum(t.stuckCount)}</td><td class="num-col">${fmtNum(t.battleTimeoutCount)}</td><td class="num-col">${fmtNum(t.teleportFailCount)}</td><td class="num-col">${fmtNum(t.errCount)}</td>`
        : '';

      const moraHtml = showMoraCols
        ? `<td class="num-col">${t.smallCount || ''}</td><td class="num-col" title="${escapeHtml(t.eliteDetails)}">${t.eliteGameCount || ''}</td><td class="num-col text-mora">${t.monsterMora ? t.monsterMora.toLocaleString() : ''}</td><td class="num-col">${t.moraPerSec || ''}</td>`
        : '';

      const diagBtn = t.startLineNumber > 0
        ? `<button class="btn ${t.hasFault ? 'btn-primary' : 'btn-ghost'} btn-xs" data-task-idx="${i}" data-err="${t.hasFault ? '1' : '0'}">${t.hasFault ? '查报错' : '详情'}</button>`
        : '';

      htmlParts.push(`
        <tr class="${t.hasFault ? 'row-fault' : ''}">
          <td class="${nameClass}" title="${escapeHtml(t.name)}">${escapeHtml(t.name)}</td>
          <td class="${timeClass}">${escapeHtml(t.startTime)}</td>
          <td class="num-col">${formatDuration(t.durationSeconds)}</td>
          ${faultHtml}
          ${moraHtml}
          <td class="picks-cell" data-task-idx="${i}" title="点击查看完整拾取物与日志">${escapeHtml(picksStr)}</td>
          <td>${diagBtn}</td>
        </tr>
      `);
    }

    if (bottomPad > 0) {
      htmlParts.push(`<tr class="spacer" aria-hidden="true" style="height:${bottomPad}px"><td colspan="${cols.length}"></td></tr>`);
    }

    tbody.innerHTML = htmlParts.join('');
  }

  tbody.addEventListener('click', (e) => {
    const trigger = e.target.closest('[data-task-idx]');
    if (!trigger) return;
    const idx = parseInt(trigger.getAttribute('data-task-idx'), 10);
    const task = tasks[idx];
    if (!task) return;
    const preferErr = trigger.getAttribute('data-err') === '1' || task.hasFault;
    openTaskDrawer(task, preferErr);
  });

  if (USE_VIRTUAL) {
    scrollWrap.addEventListener('scroll', renderSlice, { passive: true });
  }
  renderSlice();
  return scrollWrap;
}

function fmtNum(v) {
  if (!v) return '';
  return v >= 3 ? `<span class="text-danger">${v}</span>` : `<b>${v}</b>`;
}

// 表格单元格只输出文字，防止名称变成 Markdown 链接、原始 HTML 或新行。
function markdownCell(value) {
  return escapeHtml(value).replace(/([\\|\x60*_[\]~])/g, '\\$1').replace(/\r\n?|\n/g, ' ');
}

function buildMarkdownReport() {
  const p = state.payload;
  if (!p) return '';
  const k = p.kpi;
  const lines = [
    `# BetterGI 日志分析战报`,
    `- 统计范围：${p.prefs.dayRangeValue === 'All' ? '全部' : `近 ${markdownCell(p.prefs.dayRangeValue)} 天`}（共 ${p.scannedFileCount} 个日志文件）`,
    `- 配置组数：${k.groupCount} | 任务总数：${k.taskCount} | 异常任务：${k.faultTaskCount}`,
    `- 总耗时：${formatDuration(k.totalDurationSeconds)} | 拾取总计：${k.totalPickCount}`
  ];
  if (p.hasMiyousheData) {
    lines.push(`- 锄地总摩拉：${k.totalMonsterMora.toLocaleString()}（精英额度 ${k.totalEliteGameCount} / 小怪 ${k.totalSmallCount}）`);
  }
  lines.push('', '## 配置组明细', '| 配置组 | 起止时间 | 耗时 | 任务数 | 异常 | 锄地摩拉 |', '| :--- | :--- | :--- | ---: | ---: | ---: |');
  for (const g of p.groups) {
    lines.push(`| ${markdownCell(g.name)} | ${g.startTime} ~ ${g.endTime} | ${formatDuration(g.durationSeconds)} | ${g.tasks.length} | ${g.faultTaskCount} | ${g.monsterMora} |`);
  }
  return lines.join('\n');
}

function buildCsvReport() {
  const p = state.payload;
  if (!p) return '';
  const rows = [['配置组', '任务名称', '开始时间', '结束时间', '耗时(秒)', '异常', '小怪', '精英额度', '锄地摩拉', '拾取物']];
  for (const g of p.groups) {
    for (const t of g.tasks) {
      const picks = (t.picks || []).map(x => `${x.name}(${x.count})`).join('; ');
      rows.push([g.name, t.name, t.startTime, t.endTime, t.durationSeconds, t.hasFault ? '是' : '否', t.smallCount, t.eliteGameCount, t.monsterMora, picks]);
    }
  }
  // 保留引号、逗号和内嵌换行，阻止表格程序把日志名称当作公式。
  return rows.map(row => row.map(value => {
    let cell = String(value ?? '');
    if (typeof value === 'string' && /^(?:[\t\r\n]|\s*[=+@\x2d])/u.test(cell)) cell = "'" + cell;
    return '"' + cell.replace(/"/g, '""') + '"';
  }).join(',')).join('\r\n');
}

// 绑定事件
['selRange', 'selDays', 'chkMerge', 'chkFault', 'chkHoeing'].forEach(id => {
  $(id).addEventListener('change', requestQuery);
});

let delayTimer = null;
$('numDelay').addEventListener('input', () => {
  if (!state.payload?.prefs) return;
  state.version++;
  clearTimeout(delayTimer);
  delayTimer = setTimeout(requestQuery, 200);
});

$('txtSearch').addEventListener('input', (e) => {
  state.search = e.target.value.trim().toLowerCase();
  renderTopPicks(state.payload);
  renderGroups(state.payload);
});

$('chkOnlyFault').addEventListener('change', (e) => {
  state.onlyFault = e.target.checked;
  renderGroups(state.payload);
});

$('btnExpandAll').addEventListener('click', () => {
  const groups = state.payload?.groups || [];
  groups.forEach((_, idx) => state.expandedGroups.add(idx));
  state.hasInitExpanded = true;
  renderGroups(state.payload);
});

$('btnCollapseAll').addEventListener('click', () => {
  state.expandedGroups.clear();
  state.hasInitExpanded = true;
  renderGroups(state.payload);
});

$('activeDatePill').addEventListener('click', () => {
  state.selectedDateFilter = '';
  renderDailyChart(state.payload);
  renderGroupControls(state.payload);
  renderGroups(state.payload);
});

$('chartMetricSwitch').querySelectorAll('.seg-btn').forEach(btn => {
  btn.addEventListener('click', () => {
    state.chartMetric = btn.getAttribute('data-metric') || 'mora';
    $('chartMetricSwitch').querySelectorAll('.seg-btn').forEach(b => b.classList.toggle('active', b === btn));
    renderDailyChart(state.payload);
  });
});

$('btnManualCookie').addEventListener('click', () => {
  $('manualCookieBar').classList.toggle('hidden');
  if (!$('manualCookieBar').classList.contains('hidden')) $('txtManualCookie').focus();
});
$('btnCancelManualCookie').addEventListener('click', () => $('manualCookieBar').classList.add('hidden'));
$('btnSaveManualCookie').addEventListener('click', () => {
  const val = $('txtManualCookie').value.trim();
  if (!val) { showToast('请先粘贴完整 Cookie', 'warn'); return; }
  $('manualCookieBar').classList.add('hidden');
  $('txtManualCookie').value = '';
  postHost({ type: 'saveCookie', version: ++state.version, cookie: val });
});

$('btnRefresh').addEventListener('click', () => {
  if (state.payload?.prefs) requestQuery();
  else postHost({ type: 'ready', version: state.version });
});
$('btnMysLogin').addEventListener('click', () => postHost({ type: 'openMiyousheLogin', version: ++state.version }));
$('btnSyncMys').addEventListener('click', () => {
  if (state.payload?.prefs) postHost({ type: 'syncMiyoushe', version: ++state.version, prefs: collectPrefsFromUI() });
});
$('btnCopyMd').addEventListener('click', () => postHost({ type: 'exportReport', format: 'clipboard', content: buildMarkdownReport() }));
$('btnExportCsv').addEventListener('click', () => postHost({ type: 'exportReport', format: 'csv', content: buildCsvReport() }));
$('btnCloseDrawer').addEventListener('click', closeDrawer);
$('drawerBackdrop').addEventListener('click', closeDrawer);

function applyTheme(theme) {
  document.documentElement.setAttribute('data-theme', theme);
  $('btnTheme').textContent = theme === 'dark' ? '☀️ 亮色模式' : '🌙 暗色模式';
  try { localStorage.setItem('bgi_log_theme', theme); } catch { /* 离线报告可能不允许访问存储。 */ }
}

$('btnTheme').addEventListener('click', () => {
  const next = document.documentElement.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
  applyTheme(next);
});

document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape') {
    closeDrawer();
    $('manualCookieBar').classList.add('hidden');
  } else if (e.key === '/' && document.activeElement?.tagName !== 'INPUT' && document.activeElement?.tagName !== 'TEXTAREA') {
    e.preventDefault();
    $('txtSearch').focus();
  }
});

// 初始化主题
let savedTheme = window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
try { savedTheme = localStorage.getItem('bgi_log_theme') || savedTheme; } catch { /* 使用系统主题。 */ }
applyTheme(savedTheme);

document.querySelectorAll('#dailyTable th[data-sort]').forEach(th => {
  th.addEventListener('click', () => {
    const key = th.getAttribute('data-sort');
    const dir = state.dailySort.key === key && state.dailySort.dir === 'desc' ? 'asc' : 'desc';
    state.dailySort = { key, dir };
    document.querySelectorAll('#dailyTable th[data-sort]').forEach(header => {
      header.classList.toggle('sort-asc', header === th && dir === 'asc');
      header.classList.toggle('sort-desc', header === th && dir === 'desc');
    });
    renderDailyTable(state.payload);
  });
});

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener('message', (event) => {
    const msg = event.data;
    if (!msg || !msg.type) return;

    if (msg.type === 'data') {
      if (msg.version !== state.version) return;
      state.payload = msg.payload;
      if (!state.payload.groups.some(g => g.name === state.selectedGroupFilter)) state.selectedGroupFilter = '';
      if (!state.payload.dailyMora.some(d => d.date === state.selectedDateFilter)) state.selectedDateFilter = '';
      state.sortState.clear();
      closeDrawer();
      state.hasCookie = !!msg.hasCookie;
      state.hasInitExpanded = false;
      state.expandedGroups.clear();
      state.groupOnlyFault.clear();
      applyPrefsToUI(msg.payload?.prefs);
      renderAll();
    } else if (msg.type === 'queryError' && msg.version === state.version) {
      $('perfBadge').textContent = '操作失败，可刷新重试';
    } else if (msg.type === 'toast') {
      showToast(msg.message, msg.level || 'success');
    } else if (msg.type === 'syncState') {
      $('btnSyncMys').disabled = !!msg.syncing;
      $('btnSyncMys').textContent = msg.syncing ? '同步中...' : '同步札记';
      if (msg.message) showToast(msg.message, msg.failed ? 'error' : msg.syncing ? 'warn' : 'success');
    } else if (msg.type === 'errorContext') {
      if (!state.drawerTarget || state.drawerTarget.targetLine !== msg.targetLine ||
          state.drawerTarget.fileName !== msg.fileName) return;
      const lines = msg.lines || [];
      if (lines.length === 0) {
        $('drawerBody').innerHTML = '<div class="muted">未找到对应原始日志文件或行号</div>';
        return;
      }
      $('drawerBody').innerHTML = lines.map(l => {
        const isTarget = l.lineNumber === msg.targetLine;
        const isErr = l.text.includes('[ERR]') || l.text.includes('失败') || l.text.includes('异常');
        const cls = isTarget ? 'log-line target' : isErr ? 'log-line err' : 'log-line';
        return `<div class="${cls}"><span class="log-ln">${l.lineNumber}</span><span>${escapeHtml(l.text)}</span></div>`;
      }).join('');
      const targetEl = $('drawerBody').querySelector('.log-line.target');
      if (targetEl) targetEl.scrollIntoView({ block: 'center' });
    }
  });
}

// 兼容 HTML 报告直接读取内嵌数据；原始日志和账号操作只在应用看板中可用。
const reportData = $('reportData');
if (reportData) {
  state.payload = JSON.parse(reportData.textContent);
  applyPrefsToUI(state.payload.prefs);
  for (const id of ['btnMysLogin', 'btnManualCookie', 'btnSyncMys', 'btnCopyMd', 'btnExportCsv', 'btnRefresh',
                    'selRange', 'selDays', 'numDelay', 'chkMerge', 'chkFault', 'chkHoeing']) $(id).disabled = true;
  renderAll();
} else {
  postHost({ type: 'ready' });
}
