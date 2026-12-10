let streamRunning = false;
let currentZoneFilter = '';
let currentUser = null;

function esc(v) {
  return String(v ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

// ---------- Reusable Searchable + Paginated DataGrid Engine ----------
const dataGrids = {};

function createDataGrid(cfg) {
  dataGrids[cfg.key] = {
    items: [],
    search: '',
    page: 1,
    pageSize: cfg.pageSize || 10,
    initialized: false,
    ...cfg
  };
}

function initGridToolbar(key) {
  const g = dataGrids[key];
  const tb = document.getElementById(g.toolbarId);
  if (!tb || g.initialized) return;
  g.initialized = true;

  tb.className = 'grid-toolbar';
  tb.innerHTML = `
    <div class="grid-toolbar-left">
      <input type="search" id="search-${key}" class="grid-search-input" placeholder="${esc(g.searchPlaceholder || 'Search records...')}" />
      <label class="grid-pagesize-wrap" style="margin:0;">
        Show
        <select id="ps-${key}" class="grid-pagesize-select">
          <option value="5"${g.pageSize === 5 ? ' selected' : ''}>5</option>
          <option value="10"${g.pageSize === 10 ? ' selected' : ''}>10</option>
          <option value="20"${g.pageSize === 20 ? ' selected' : ''}>20</option>
          <option value="50"${g.pageSize === 50 ? ' selected' : ''}>50</option>
        </select>
        entries
      </label>
    </div>
    <div class="grid-toolbar-right btn-wrap">
      ${g.createLabel ? `<button type="button" class="primary" id="create-${key}">${esc(g.createLabel)}</button>` : ''}
      ${g.onRefresh ? `<button type="button" class="secondary" id="refresh-${key}">Refresh</button>` : ''}
    </div>
  `;

  document.getElementById(`search-${key}`).addEventListener('input', e => {
    g.search = e.target.value;
    g.page = 1;
    renderDataGrid(key);
  });

  document.getElementById(`ps-${key}`).addEventListener('change', e => {
    g.pageSize = Number(e.target.value) || 10;
    g.page = 1;
    renderDataGrid(key);
  });

  if (g.createLabel && g.onCreate) {
    document.getElementById(`create-${key}`).addEventListener('click', g.onCreate);
  }
  if (g.onRefresh) {
    document.getElementById(`refresh-${key}`).addEventListener('click', g.onRefresh);
  }
}

function setGridData(key, items) {
  const g = dataGrids[key];
  if (!g) return;
  g.items = Array.isArray(items) ? items : [];
  initGridToolbar(key);
  renderDataGrid(key);
}

function goGridPage(key, pageNum) {
  const g = dataGrids[key];
  if (!g) return;
  const totalPages = Math.max(1, Math.ceil(getFilteredGridItems(g).length / g.pageSize));
  const parsed = Number(pageNum);
  g.page = Number.isFinite(parsed) ? Math.min(totalPages, Math.max(1, Math.trunc(parsed))) : 1;
  renderDataGrid(key);
}

function getFilteredGridItems(g) {
  const q = (g.search || '').trim().toLowerCase();
  if (!q) return g.items;
  return g.items.filter(item => g.matchText(item).toLowerCase().includes(q));
}

function renderDataGrid(key) {
  const g = dataGrids[key];
  if (!g) return;
  initGridToolbar(key);

  const filtered = getFilteredGridItems(g);
  const totalCount = g.items.length;
  const filteredCount = filtered.length;
  const totalPages = Math.max(1, Math.ceil(filteredCount / g.pageSize));
  if (g.page > totalPages) g.page = totalPages;
  if (g.page < 1) g.page = 1;

  const startIdx = filteredCount === 0 ? 0 : (g.page - 1) * g.pageSize;
  const endIdx = Math.min(filteredCount, startIdx + g.pageSize);
  const pageItems = filtered.slice(startIdx, endIdx);

  const tbody = document.getElementById(g.bodyId);
  if (tbody) {
    tbody.innerHTML = pageItems.length === 0
      ? `<tr><td colspan="${g.colSpan}" style="text-align:center; color:var(--muted); padding:16px;">${esc(g.emptyMessage || 'No matching records found.')}</td></tr>`
      : pageItems.map(g.renderRow).join('');
  }

  const pager = document.getElementById(g.pagerId);
  if (pager) {
    const showFrom = filteredCount === 0 ? 0 : startIdx + 1;
    const filterNote = g.search.trim() ? ` (filtered from ${totalCount} total)` : '';
    pager.className = 'grid-pager';
    pager.innerHTML = `
      <div class="pager-info">
        Showing <strong>${showFrom}</strong> to <strong>${endIdx}</strong> of <strong>${filteredCount}</strong> records${filterNote}
      </div>
      <div class="pager-controls">
        <button type="button" class="pg-btn" onclick="goGridPage('${key}', 1)" ${g.page <= 1 ? 'disabled' : ''}>⏮ First</button>
        <button type="button" class="pg-btn" onclick="goGridPage('${key}', ${g.page - 1})" ${g.page <= 1 ? 'disabled' : ''}>◀ Prev</button>
        <span class="pg-status">Page <strong>${g.page}</strong> of <strong>${totalPages}</strong></span>
        <button type="button" class="pg-btn" onclick="goGridPage('${key}', ${g.page + 1})" ${g.page >= totalPages ? 'disabled' : ''}>Next ▶</button>
        <button type="button" class="pg-btn" onclick="goGridPage('${key}', ${totalPages})" ${g.page >= totalPages ? 'disabled' : ''}>Last ⏭</button>
        <span class="pg-goto-wrap">
          Go to:
          <input type="number" min="1" max="${totalPages}" value="${g.page}" id="goto-${key}" class="pg-goto-input"
                 onkeydown="if(event.key==='Enter'){ goGridPage('${key}', this.value); }" />
          <button type="button" class="pg-btn" onclick="goGridPage('${key}', document.getElementById('goto-${key}').value)">Go</button>
        </span>
      </div>
    `;
  }
}

// Register all 11 tables in the control panel
createDataGrid({
  key: 'bookings',
  toolbarId: 'recentBookingsToolbar',
  bodyId: 'recentBookingsBody',
  pagerId: 'recentBookingsPager',
  colSpan: 5,
  pageSize: 5,
  searchPlaceholder: 'Search booking ID, group, slot, status...',
  emptyMessage: 'No QR bookings found.',
  matchText: b => `${b.bookingId} ${b.groupId || ''} ${b.slotId} ${b.status}`,
  renderRow: b => `
    <tr>
      <td class="mono">${esc(b.bookingId)}</td>
      <td class="mono">${esc(b.groupId || '—')}</td>
      <td class="mono">${esc(b.slotId)}</td>
      <td>${esc(b.status)}</td>
      <td><button type="button" class="secondary btn-sm" onclick="document.getElementById('counterQrToken').value='${esc(b.signedQrToken)}'">Use QR</button></td>
    </tr>`
});

createDataGrid({
  key: 'wristbands',
  toolbarId: 'wristbandPoolToolbar',
  bodyId: 'wristbandPoolBody',
  pagerId: 'wristbandPoolPager',
  colSpan: 6,
  pageSize: 10,
  searchPlaceholder: 'Search TID, status, booking ID, waterproof...',
  emptyMessage: 'No wristbands found in pool.',
  matchText: w => {
    const st = typeof w.status === 'number'
      ? ['InStock', 'AssignedToCounter', 'Active', 'Returned', 'Sanitizing', 'Retired'][w.status]
      : w.status;
    return `${w.tid} ${st} ${w.activeBookingId || ''} ${w.waterproofRating}`;
  },
  renderRow: w => {
    const st = typeof w.status === 'number'
      ? ['InStock', 'AssignedToCounter', 'Active', 'Returned', 'Sanitizing', 'Retired'][w.status]
      : w.status;
    return `
      <tr>
        <td class="mono">${esc(w.tid)}</td>
        <td><span class="pill ${st === 'Active' ? 'ok' : (st === 'Returned' ? 'warn' : '')}">${esc(st)}</span></td>
        <td>${w.reuseCount}</td>
        <td class="mono">${esc(w.activeBookingId || '—')}</td>
        <td>${esc(w.waterproofRating)}</td>
        <td>
          <div class="btn-wrap" style="gap:6px;">
            ${st === 'Active' ? `<button type="button" class="secondary btn-sm" onclick="returnBand('${esc(w.tid)}')">Return</button>` : ''}
            ${st === 'Returned' ? `<button type="button" class="success btn-sm" onclick="sanitizeBand('${esc(w.tid)}')">Sanitize</button>` : ''}
            ${st === 'InStock' ? `<button type="button" class="secondary btn-sm" onclick="pickBandForIssue('${esc(w.tid)}')">Pick</button>` : ''}
          </div>
        </td>
      </tr>`;
  }
});

createDataGrid({
  key: 'activeWristbands',
  toolbarId: 'activeWristbandsToolbar',
  bodyId: 'activeWristbandsBody',
  pagerId: 'activeWristbandsPager',
  colSpan: 5,
  pageSize: 10,
  searchPlaceholder: 'Search wristband TID, booking, group, zone, gate...',
  emptyMessage: 'No active wristbands found in this zone yet.',
  matchText: w => `${w.tid} ${w.bookingId || ''} ${w.groupId || ''} ${w.currentZoneName} ${w.lastGateId} ${w.lastDirection}`,
  renderRow: w => `
    <tr>
      <td class="mono">${esc(w.tid)}<br><span style="color:var(--muted);">${esc(w.bookingId || '')}</span></td>
      <td class="mono">${esc(w.groupId || '—')}</td>
      <td><strong>${esc(w.currentZoneName)}</strong></td>
      <td>${esc(w.lastGateId)} (${esc(w.lastDirection)})</td>
      <td><button type="button" class="secondary btn-sm" onclick="viewHistory('${esc(w.tid)}')">History</button></td>
    </tr>`
});

createDataGrid({
  key: 'events',
  toolbarId: 'eventsToolbar',
  bodyId: 'adminEventsBody',
  pagerId: 'eventsPager',
  colSpan: 7,
  pageSize: 10,
  searchPlaceholder: 'Search event ID, title, dates, venue...',
  createLabel: '+ Create New Event',
  onCreate: () => openEventForm(null),
  onRefresh: () => loadAdminAll(),
  emptyMessage: 'No events configured yet.',
  matchText: ev => `${ev.eventId} ${ev.title} ${ev.eventDates} ${ev.venueName} ${ev.expectedFootfall} ${ev.isActive ? 'ACTIVE' : 'Draft'}`,
  renderRow: ev => `
    <tr>
      <td class="mono">${esc(ev.eventId)}</td>
      <td><strong>${esc(ev.title)}</strong></td>
      <td>${esc(ev.eventDates)}</td>
      <td>${esc(ev.venueName)}<br><span style="color:var(--muted); font-size:0.75rem;">${esc(ev.venueSize)}</span></td>
      <td>${esc(ev.expectedFootfall)}</td>
      <td>${ev.isActive ? '<span class="pill ok">ACTIVE</span>' : '<span class="pill">Draft</span>'}</td>
      <td>
        <div class="btn-wrap" style="gap:6px; flex-wrap:nowrap;">
          <button type="button" class="secondary btn-sm" onclick="openEventForm('${esc(ev.eventId)}')">Edit</button>
          ${ev.isActive ? '' : `<button type="button" class="success btn-sm" onclick="activateEvent('${esc(ev.eventId)}')">Activate</button>`}
          ${ev.isActive ? '' : `<button type="button" class="danger btn-sm" onclick="deleteEventMaster('${esc(ev.eventId)}')">Delete</button>`}
        </div>
      </td>
    </tr>`
});

createDataGrid({
  key: 'zones',
  toolbarId: 'zonesToolbar',
  bodyId: 'adminZonesBody',
  pagerId: 'zonesPager',
  colSpan: 6,
  pageSize: 10,
  searchPlaceholder: 'Search zone ID, name, capacity, status...',
  createLabel: '+ Create New Zone',
  onCreate: () => openZoneForm(null),
  onRefresh: () => loadAdminAll(),
  emptyMessage: 'No zones configured.',
  matchText: z => `${z.zoneId} ${z.name} ${z.maxCapacity} ${z.entryStopped ? 'STOPPED' : 'OPEN'}`,
  renderRow: z => `
    <tr>
      <td class="mono">${esc(z.zoneId)}</td>
      <td><strong>${esc(z.name)}</strong></td>
      <td>${z.maxCapacity.toLocaleString()}</td>
      <td>${z.warningThresholdPct}% / ${z.criticalThresholdPct}%</td>
      <td>${z.entryStopped ? '<span class="pill crit">STOPPED</span>' : '<span class="pill ok">OPEN</span>'}</td>
      <td>
        <div class="btn-wrap" style="gap:6px; flex-wrap:nowrap;">
          <button type="button" class="secondary btn-sm" onclick="openZoneForm('${esc(z.zoneId)}')">Edit</button>
          <button type="button" class="danger btn-sm" onclick="deleteZoneMaster('${esc(z.zoneId)}')">Delete</button>
        </div>
      </td>
    </tr>`
});

createDataGrid({
  key: 'gates',
  toolbarId: 'gatesToolbar',
  bodyId: 'adminGatesBody',
  pagerId: 'gatesPager',
  colSpan: 6,
  pageSize: 10,
  searchPlaceholder: 'Search gate ID, zone ID, gate name, direction...',
  createLabel: '+ Create New RFID Gate',
  onCreate: () => openGateForm(null),
  onRefresh: () => loadAdminAll(),
  emptyMessage: 'No RFID gates configured.',
  matchText: gt => `${gt.gateId} ${gt.zoneId} ${gt.name} ${gt.defaultDirection} ${gt.readerProtocol}`,
  renderRow: gt => {
    const dir = typeof gt.defaultDirection === 'number' ? ['In', 'Out'][gt.defaultDirection] : gt.defaultDirection;
    return `
      <tr>
        <td class="mono">${esc(gt.gateId)}</td>
        <td class="mono">${esc(gt.zoneId)}</td>
        <td><strong>${esc(gt.name)}</strong></td>
        <td><span class="pill ${dir === 'In' ? 'ok' : 'warn'}">${esc(dir)}</span></td>
        <td class="mono">${esc(gt.readerProtocol)}</td>
        <td>
          <div class="btn-wrap" style="gap:6px; flex-wrap:nowrap;">
            <button type="button" class="secondary btn-sm" onclick="openGateForm('${esc(gt.gateId)}')">Edit</button>
            <button type="button" class="danger btn-sm" onclick="deleteGateMaster('${esc(gt.gateId)}')">Delete</button>
          </div>
        </td>
      </tr>`;
  }
});

createDataGrid({
  key: 'slots',
  toolbarId: 'slotsToolbar',
  bodyId: 'adminSlotsBody',
  pagerId: 'slotsPager',
  colSpan: 8,
  pageSize: 10,
  searchPlaceholder: 'Search slot ID, visit date, window, gate code...',
  createLabel: '+ Create New Time Slot',
  onCreate: () => openSlotForm(null),
  onRefresh: () => loadAdminAll(),
  emptyMessage: 'No time slots configured.',
  matchText: s => `${s.slotId} ${s.visitDate} ${s.windowLabel} ${s.gateCode}`,
  renderRow: s => {
    const rem = Math.max(0, s.totalCapacity - s.reservedCount);
    return `
      <tr>
        <td class="mono">${esc(s.slotId)}</td>
        <td class="mono">${esc(s.visitDate)}</td>
        <td>${esc(s.windowLabel)}</td>
        <td class="mono">${esc(s.gateCode)}</td>
        <td>${s.totalCapacity.toLocaleString()}</td>
        <td>${s.reservedCount.toLocaleString()}</td>
        <td><strong>${rem.toLocaleString()}</strong></td>
        <td>
          <div class="btn-wrap" style="gap:6px; flex-wrap:nowrap;">
            <button type="button" class="secondary btn-sm" onclick="openSlotForm('${esc(s.slotId)}')">Edit</button>
            <button type="button" class="danger btn-sm" onclick="deleteSlotMaster('${esc(s.slotId)}')">Delete</button>
          </div>
        </td>
      </tr>`;
  }
});

createDataGrid({
  key: 'users',
  toolbarId: 'usersToolbar',
  bodyId: 'adminUsersBody',
  pagerId: 'usersPager',
  colSpan: 6,
  pageSize: 10,
  searchPlaceholder: 'Search login ID, full name, role, status...',
  createLabel: '+ Create New Staff User',
  onCreate: () => openUserForm(null),
  onRefresh: () => loadAdminAll(),
  emptyMessage: 'No staff users found.',
  matchText: u => {
    const roleName = typeof u.role === 'number' ? ['CounterOperator', 'CommandCenter', 'AdminDpo'][u.role] : u.role;
    return `${u.loginId} ${u.fullName} ${roleName} ${u.isActive ? 'Active' : 'Disabled'}`;
  },
  renderRow: u => {
    const roleName = typeof u.role === 'number' ? ['CounterOperator', 'CommandCenter', 'AdminDpo'][u.role] : u.role;
    const lastLogin = u.lastLoginUtc ? new Date(u.lastLoginUtc).toLocaleString() : 'Never';
    return `
      <tr>
        <td class="mono">${esc(u.loginId)}</td>
        <td><strong>${esc(u.fullName)}</strong></td>
        <td><span class="pill">${esc(roleName)}</span></td>
        <td>${u.isActive ? '<span class="pill ok">Active</span>' : '<span class="pill crit">Disabled</span>'}</td>
        <td style="font-size:0.78rem; color:var(--muted);">${esc(lastLogin)}</td>
        <td>
          <div class="btn-wrap" style="gap:6px; flex-wrap:nowrap;">
            <button type="button" class="secondary btn-sm" onclick="openUserForm('${esc(u.loginId)}')">Edit</button>
            ${u.loginId === 'admin' ? '' : `<button type="button" class="secondary btn-sm" onclick="toggleUserActive('${esc(u.loginId)}', ${!u.isActive})">${u.isActive ? 'Disable' : 'Enable'}</button>`}
            ${u.loginId === 'admin' ? '' : `<button type="button" class="danger btn-sm" onclick="deleteStaffUser('${esc(u.loginId)}')">Delete</button>`}
          </div>
        </td>
      </tr>`;
  }
});

createDataGrid({
  key: 'dspm',
  toolbarId: 'dspmToolbar',
  bodyId: 'dspmMapBody',
  pagerId: 'dspmPager',
  colSpan: 5,
  pageSize: 10,
  searchPlaceholder: 'Search store, table, classification, safeguard...',
  emptyMessage: 'No DSPM classification records.',
  matchText: a => `${a.storeName} ${a.tableOrTopic} ${a.classification} ${a.containsPii ? 'YES' : 'ZERO PII'} ${a.encryptionStandard}`,
  renderRow: a => `
    <tr>
      <td>${esc(a.storeName)}</td>
      <td class="mono">${esc(a.tableOrTopic)}</td>
      <td><span class="pill ${a.containsPii ? 'warn' : 'ok'}">${esc(a.classification)}</span></td>
      <td>${a.containsPii ? 'YES (Locked)' : 'ZERO PII'}</td>
      <td>${esc(a.encryptionStandard)}</td>
    </tr>`
});

createDataGrid({
  key: 'vault',
  toolbarId: 'vaultToolbar',
  bodyId: 'vaultBody',
  pagerId: 'vaultPager',
  colSpan: 4,
  pageSize: 5,
  searchPlaceholder: 'Search token, ID type, masked ID, status...',
  emptyMessage: 'No PII vault entries found.',
  matchText: v => `${v.personTokenId} ${v.identityType === 0 || v.identityType === 'AadhaarUid' ? 'Aadhaar' : 'NRI Passport'} ${v.maskedIdentifier} ${v.isPurged ? 'PURGED' : 'ACTIVE'}`,
  renderRow: v => `
    <tr>
      <td class="mono">${esc(v.personTokenId)}</td>
      <td>${v.identityType === 0 || v.identityType === 'AadhaarUid' ? 'Aadhaar' : 'NRI Passport'}</td>
      <td class="mono">${esc(v.maskedIdentifier)}</td>
      <td>${v.isPurged ? '<span class="pill warn">PURGED</span>' : '<span class="pill ok">ACTIVE</span>'}</td>
    </tr>`
});

createDataGrid({
  key: 'audit',
  toolbarId: 'auditToolbar',
  bodyId: 'auditBody',
  pagerId: 'auditPager',
  colSpan: 4,
  pageSize: 5,
  searchPlaceholder: 'Search time, actor, action, outcome...',
  emptyMessage: 'No audit events recorded yet.',
  matchText: a => `${a.timestampUtc} ${a.actor} ${a.action} ${a.outcome}`,
  renderRow: a => `
    <tr>
      <td class="mono">${esc(a.timestampUtc.slice(11, 19))}</td>
      <td>${esc(a.actor)}</td>
      <td class="mono">${esc(a.action)}</td>
      <td>${esc(a.outcome)}</td>
    </tr>`
});

// ---------- Session, Navigation & Separate List / Form View Controllers ----------
async function initAuthSession() {
  const res = await fetch('/api/auth/me');
  if (!res.ok) {
    window.location.replace('/login.html');
    return false;
  }
  currentUser = await res.json();
  document.getElementById('loggedInUserBadge').textContent = `${currentUser.fullName} (${currentUser.role})`;
  applyRoleVisibility(currentUser.role);
  return true;
}

async function logoutStaff() {
  await fetch('/api/auth/logout', { method: 'POST' });
  window.location.replace('/login.html');
}

function toggleAdminSidebar() {
  document.getElementById('adminSidebar').classList.toggle('open');
}

function showMasterListOnly(prefix) {
  const listEl = document.getElementById(`${prefix}ListView`);
  const formEl = document.getElementById(`${prefix}FormView`);
  if (listEl) listEl.style.display = 'block';
  if (formEl) formEl.style.display = 'none';
}

function showMasterFormOnly(prefix) {
  const listEl = document.getElementById(`${prefix}ListView`);
  const formEl = document.getElementById(`${prefix}FormView`);
  if (listEl) listEl.style.display = 'none';
  if (formEl) formEl.style.display = 'block';
}

function openAdminPage(tabId) {
  const btn = document.querySelector(`.nav-item[data-tab="${tabId}"]`);
  const panel = document.getElementById('tab-' + tabId);
  if (!btn || !panel) return;

  document.querySelectorAll('.nav-item').forEach(b => b.classList.remove('active'));
  document.querySelectorAll('.panel').forEach(p => p.classList.remove('active'));
  btn.classList.add('active');
  panel.classList.add('active');

  const sectionLabels = {
    counter: 'COUNTER OPERATIONS',
    command: 'COMMAND & CONTROL',
    admin: 'ADMIN MASTERS & VIEW ALL',
    dpdp: 'DPDP ACT 2023 & SECURITI'
  };
  document.getElementById('adminPageSection').textContent = sectionLabels[btn.dataset.section] || 'ADMIN PANEL';
  document.getElementById('adminPageTitle').textContent = btn.dataset.title || btn.textContent.trim();
  document.getElementById('adminPageDesc').textContent = btn.dataset.desc || '';
  document.getElementById('adminSidebar').classList.remove('open');

  // Always default master tabs to their List Page view when clicked from menu
  if (tabId === 'admin-events') showMasterListOnly('events');
  if (tabId === 'admin-zones') showMasterListOnly('zones');
  if (tabId === 'admin-gates') showMasterListOnly('gates');
  if (tabId === 'admin-slots') showMasterListOnly('slots');
  if (tabId === 'admin-users') showMasterListOnly('users');

  if (tabId.startsWith('counter-')) {
    loadWristbands();
    loadRecentBookings();
    loadCounterSlots();
  } else if (tabId.startsWith('command-')) {
    refreshCommandCenter();
  } else if (tabId.startsWith('admin-')) {
    loadAdminAll();
  } else if (tabId.startsWith('dpdp-')) {
    loadDpdpPanel();
  }
}

function applyRoleVisibility(role) {
  const defaultTab = role === 'CommandCenter'
    ? 'command-map'
    : (role === 'AdminDpo' ? 'admin-events' : 'counter-qr');

  document.querySelectorAll('.sidebar-group').forEach(group => {
    const sec = group.dataset.section;
    if (role === 'AdminDpo') group.style.display = '';
    else if (role === 'CounterOperator') group.style.display = sec === 'counter' ? '' : 'none';
    else if (role === 'CommandCenter') group.style.display = sec === 'command' ? '' : 'none';
  });

  openAdminPage(defaultTab);
}

document.querySelectorAll('.nav-item').forEach(btn => {
  btn.addEventListener('click', () => openAdminPage(btn.dataset.tab));
});

// ---------- Counter Functions ----------
function onCounterIdTypeChange() {
  const t = document.getElementById('cIdType').value;
  const m = document.getElementById('cVerifyMethod');
  if (t === 'AadhaarUid') {
    m.innerHTML = `<option value="AadhaarSandboxOtp">Aadhaar Verhoeff + Counter Check</option><option value="AadhaarOfflineXml">UIDAI Offline XML</option>`;
    document.getElementById('cCountry').value = 'IND';
  } else {
    m.innerHTML = `<option value="PassportSandbox">Passport Sandbox</option><option value="PassportMrzOcr">ICAO 9303 MRZ</option>`;
    document.getElementById('cCountry').value = 'USA';
  }
}

function genValidVerhoeffAadhaar() {
  const d = [
    [0,1,2,3,4,5,6,7,8,9],[1,2,3,4,0,6,7,8,9,5],[2,3,4,0,1,7,8,9,5,6],[3,4,0,1,2,8,9,5,6,7],[4,0,1,2,3,9,5,6,7,8],
    [5,9,8,7,6,0,4,3,2,1],[6,5,9,8,7,1,0,4,3,2],[7,6,5,9,8,2,1,0,4,3],[8,7,6,5,9,3,2,1,0,4],[9,8,7,6,5,4,3,2,1,0]
  ];
  const p = [
    [0,1,2,3,4,5,6,7,8,9],[1,5,7,6,2,8,3,0,9,4],[5,8,0,3,7,9,6,1,4,2],[8,9,1,6,0,4,3,5,2,7],
    [9,4,5,3,1,2,6,8,7,0],[4,2,8,6,5,7,3,9,0,1],[2,7,9,3,8,0,6,4,1,5],[7,0,4,6,9,1,3,2,5,8]
  ];
  const inv = [0,4,3,2,1,5,6,7,8,9];
  const arr = [Math.floor(2 + Math.random() * 8)];
  for (let i = 1; i < 11; i++) arr.push(Math.floor(Math.random() * 10));
  let c = 0;
  const rev = [...arr].reverse();
  for (let i = 0; i < rev.length; i++) c = d[c][p[(i + 1) % 8][rev[i]]];
  arr.push(inv[c]);
  return arr.join('');
}

function fillCounterAadhaar() {
  document.getElementById('cIdType').value = 'AadhaarUid';
  onCounterIdTypeChange();
  document.getElementById('cIdInput').value = genValidVerhoeffAadhaar();
}

function fillCounterMrz() {
  document.getElementById('cIdType').value = 'NriPassport';
  onCounterIdTypeChange();
  document.getElementById('cVerifyMethod').value = 'PassportMrzOcr';
  document.getElementById('cIdInput').value = 'P<USADOE<<JOHN<<<<<<<<<<<<<<<<<<<<<<<<<<<<<<\nL898902C36USA6908061M9406236ZE184226B<<<<<14';
  document.getElementById('cFullName').value = 'John Doe';
}

async function loadCounterSlots() {
  const today = new Date(Date.now() + 5.5 * 3600 * 1000).toISOString().slice(0, 10);
  const res = await fetch(`/api/slots?date=${today}`);
  const slots = await res.json();
  document.getElementById('cSlotSelect').innerHTML = slots.map(s =>
    `<option value="${esc(s.slotId)}">${esc(s.windowLabel)} • ${esc(s.gateCode)} (${s.remainingCapacity.toLocaleString()} left)</option>`
  ).join('');
}

async function loadRecentBookings() {
  const res = await fetch('/api/bookings?limit=250');
  const list = await res.json();
  setGridData('bookings', list);
}

async function connectWebSerial() {
  const statusEl = document.getElementById('serialStatus');
  if (!('serial' in navigator)) {
    statusEl.textContent = 'WebSerial unsupported; Simulator active';
    return;
  }
  try {
    const port = await navigator.serial.requestPort();
    await port.open({ baudRate: 115200 });
    statusEl.textContent = 'USB/Serial Reader Connected';
  } catch (err) {
    statusEl.textContent = `Simulator Mode (${err.message})`;
  }
}

async function verifyQrOnly() {
  const token = document.getElementById('counterQrToken').value.trim();
  const res = await fetch('/api/qr/verify', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ qrToken: token })
  });
  const data = await res.json();
  document.getElementById('counterFeedback').innerHTML = data.valid
    ? `<div class="alert ok">Valid QR! Booking: <strong>${esc(data.payload.bookingId)}</strong> • Slot: ${esc(data.payload.slotId)}</div>`
    : `<div class="alert err">QR Invalid: ${esc(data.error)}</div>`;
}

async function issueWristband() {
  const res = await fetch('/api/wristbands/issue', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      qrToken: document.getElementById('counterQrToken').value.trim(),
      tid: document.getElementById('counterTid').value.trim(),
      counterId: document.getElementById('counterId').value.trim()
    })
  });
  const data = await res.json();
  const fb = document.getElementById('counterFeedback');
  if (!res.ok || !data.issued) {
    fb.innerHTML = `<div class="alert err">${esc(data.error || 'Issuance failed')}</div>`;
    return;
  }
  document.getElementById('simTidInput').value = data.wristband.tid;
  fb.innerHTML = `<div class="alert ok">Issued Waterproof Band <strong>${esc(data.wristband.tid)}</strong> to <strong>${esc(data.wristband.activeBookingId)}</strong></div>`;
  loadWristbands();
  loadRecentBookings();
}

async function counterRegisterAndIssue() {
  const methodMap = { AadhaarOfflineXml: 0, AadhaarSandboxOtp: 1, PassportMrzOcr: 2, PassportSandbox: 3 };
  const res = await fetch('/api/counter/register-and-issue', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      identityType: document.getElementById('cIdType').value === 'AadhaarUid' ? 0 : 1,
      verificationMethod: methodMap[document.getElementById('cVerifyMethod').value],
      identifierOrPayload: document.getElementById('cIdInput').value,
      fullName: document.getElementById('cFullName').value,
      gender: document.getElementById('cGender').value,
      phoneNumber: document.getElementById('cPhone').value,
      email: null,
      emergencyContactName: document.getElementById('cEmergName').value,
      emergencyContactPhone: document.getElementById('cEmergPhone').value,
      bloodGroup: document.getElementById('cBloodGroup').value,
      medicalHistory: document.getElementById('cMedicalHistory').value.trim() || null,
      groupId: document.getElementById('cGroupId').value.trim() || null,
      groupName: document.getElementById('cGroupName').value.trim() || null,
      dateOfBirth: null,
      metadata: document.getElementById('cCountry').value,
      slotId: document.getElementById('cSlotSelect').value,
      consentAccepted: document.getElementById('cConsent').checked,
      language: 'en',
      tid: document.getElementById('cTid').value.trim(),
      counterId: document.getElementById('counterId').value.trim()
    })
  });
  const data = await res.json();
  const fb = document.getElementById('counterWalkInFeedback');
  if (!res.ok) {
    fb.innerHTML = `<div class="alert err">${esc(data.error)}</div>`;
    return;
  }
  document.getElementById('simTidInput').value = data.wristband.tid;
  fb.innerHTML = `<div class="alert ok">Registered <strong>${esc(data.verifiedDisplayName)}</strong> (${esc(data.groupId)}) &amp; Issued Wristband <strong>${esc(data.wristband.tid)}</strong>!</div>`;
  loadWristbands();
  loadRecentBookings();
}

function pickBandForIssue(tid) {
  document.getElementById('counterTid').value = tid;
  openAdminPage('counter-qr');
}

async function loadWristbands() {
  const res = await fetch('/api/wristbands?limit=1000');
  const list = await res.json();
  setGridData('wristbands', list);
}

async function returnBand(tid) {
  await fetch(`/api/wristbands/${encodeURIComponent(tid)}/return`, { method: 'POST' });
  loadWristbands();
}

async function sanitizeBand(tid) {
  await fetch('/api/wristbands/sanitize', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ tid }) });
  loadWristbands();
}

async function sanitizeAllReturned() {
  await fetch('/api/wristbands/sanitize', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({}) });
  loadWristbands();
}

// ---------- Command & Control Center Functions ----------
async function refreshCommandCenter() {
  const [repRes, gatesRes] = await Promise.all([
    fetch('/api/reports/cumulative'),
    fetch('/api/tracking/gates')
  ]);
  const rep = await repRes.json();
  const gates = await gatesRes.json();

  const stoppedCount = rep.zones.filter(z => z.entryStopped).length;
  document.getElementById('commandKpis').innerHTML = `
    <div class="kpi"><div class="label">Total Registered Passes</div><div class="val">${rep.totalBookings.toLocaleString()}</div><div class="sub">Domestic: ${rep.domesticBookings} • NRI: ${rep.nriBookings}</div></div>
    <div class="kpi"><div class="label">Active Wristbands Inside</div><div class="val">${rep.activeWristbands.toLocaleString()}</div><div class="sub">Total Pool: ${rep.totalWristbandsInPool} • Reused: ${rep.totalReuseCycles}</div></div>
    <div class="kpi"><div class="label">Live Crowd Count</div><div class="val">${rep.activeCrowdHeadcount.toLocaleString()}</div><div class="sub">${stoppedCount > 0 ? stoppedCount + ' Zone(s) Entry Stopped' : 'All Zones Open'}</div></div>
    <div class="kpi"><div class="label">Total Gate Scans</div><div class="val">${rep.totalMovementEvents.toLocaleString()}</div><div class="sub">Zero-PII Crowd Analytics</div></div>
  `;

  renderZoneMapCards(rep.zones);

  const gateSel = document.getElementById('simGateSelect');
  if (gateSel.options.length === 0) {
    gateSel.innerHTML = gates.map(g => `<option value="${esc(g.gateId)}">${esc(g.gateId)} (${esc(g.zoneId)} • ${esc(g.defaultDirection)})</option>`).join('');
  }

  loadActiveWristbands();
}

function laymanAlertText(z) {
  if (z.entryStopped) return { label: 'ENTRY STOPPED (HOLD)', cls: 'crit' };
  if (z.alertLevel === 'CRITICAL') return { label: 'Near Full — Consider Hold', cls: 'crit' };
  if (z.alertLevel === 'WARNING') return { label: 'Getting Busy', cls: 'warn' };
  return { label: 'Smooth Flow', cls: 'ok' };
}

function renderZoneMapCards(zones) {
  document.getElementById('zoneMapCards').innerHTML = zones.map(z => {
    const info = laymanAlertText(z);
    return `
      <div class="zone-card ${z.alertLevel}">
        <div class="row" style="justify-content:space-between;">
          <strong style="cursor:pointer;" onclick="filterZoneWristbands('${esc(z.zoneId)}')">${esc(z.zoneName)}</strong>
          <span class="pill ${info.cls}">${info.label}</span>
        </div>
        <div style="font-size:0.8rem; color:var(--muted); margin-top:4px;">
          Inside Now: <strong>${z.currentOccupancy.toLocaleString()}</strong> / ${z.maxCapacity.toLocaleString()} (${z.occupancyPercent}%)
        </div>
        <div class="progress-track">
          <div class="progress-fill ${z.alertLevel}" style="width:${Math.min(100, z.occupancyPercent)}%"></div>
        </div>
        <div class="row mt-12">
          <button type="button" class="secondary" style="font-size:0.76rem;" onclick="filterZoneWristbands('${esc(z.zoneId)}')">View Inside</button>
          ${z.entryStopped
            ? `<button type="button" class="success" style="font-size:0.76rem;" onclick="toggleZoneHold('${esc(z.zoneId)}', false)">Resume Entry</button>`
            : `<button type="button" class="danger" style="font-size:0.76rem;" onclick="toggleZoneHold('${esc(z.zoneId)}', true)">Stop Entry</button>`}
        </div>
      </div>`;
  }).join('');
}

async function toggleZoneHold(zoneId, stopEntry) {
  await fetch(`/api/command/zones/${encodeURIComponent(zoneId)}/entry-control`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ stopEntry, reason: stopEntry ? 'Capacity Control Hold by Command Center' : null })
  });
  refreshCommandCenter();
}

function filterZoneWristbands(zoneId) {
  currentZoneFilter = zoneId;
  document.getElementById('activeZoneLabel').textContent = zoneId || 'All Zones';
  if (!document.getElementById('tab-command-live').classList.contains('active')) {
    openAdminPage('command-live');
  } else {
    loadActiveWristbands();
  }
}

async function loadActiveWristbands() {
  const url = currentZoneFilter
    ? `/api/command/active-wristbands?zoneId=${encodeURIComponent(currentZoneFilter)}&limit=500`
    : '/api/command/active-wristbands?limit=500';
  const res = await fetch(url);
  const list = await res.json();
  setGridData('activeWristbands', list);
}

async function viewHistory(tid) {
  const res = await fetch(`/api/command/history/${encodeURIComponent(tid)}`);
  const trail = await res.json();
  const el = document.getElementById('selectedHistoryPanel');
  el.innerHTML = trail.length === 0
    ? `<div class="alert info">No gate movements recorded yet for ${esc(tid)} (still at Entry Counter).</div>`
    : `<div class="alert info"><strong>Movement History for ${esc(tid)}:</strong><br>` +
      trail.map(t => `${esc(t.eventTimeUtc.slice(11, 19))} UTC • <strong>${esc(t.zoneName)}</strong> via ${esc(t.gateName)} (${esc(t.direction)})`).join('<br>') +
      `</div>`;
}

async function searchAnyone() {
  const q = document.getElementById('searchQuery').value.trim();
  const res = await fetch(`/api/command/search?q=${encodeURIComponent(q)}`);
  const matches = await res.json();
  const out = document.getElementById('searchResults');
  if (matches.length === 0) {
    out.innerHTML = `<div class="alert err">No visitor, group, booking, or wristband matched "${esc(q)}".</div>`;
    return;
  }

  out.innerHTML = matches.map(m => `
    <div class="zone-card" style="margin-bottom:10px;">
      <div class="row" style="justify-content:space-between;">
        <strong>${esc(m.fullName)} (${esc(m.gender)})</strong>
        <div class="btn-wrap" style="gap:6px; flex-wrap:nowrap;">
          <span class="pill crit">Blood: ${esc(m.bloodGroup || 'Unknown')}</span>
          <span class="pill ok">${esc(m.visitorCategory)} • ${esc(m.bookingStatus)}</span>
        </div>
      </div>
      <div style="font-size:0.8rem; margin-top:4px;">
        Phone: <strong>${esc(m.phone)}</strong> • Emergency: <strong>${esc(m.emergencyContact)}</strong><br>
        Medical History: <strong>${esc(m.medicalHistory || 'None reported')}</strong><br>
        Group: <strong>${esc(m.groupId || '—')}</strong> (${esc(m.groupName || 'Individual')}) • Wristband: <span class="mono">${esc(m.tid || 'Not Issued Yet')}</span>
      </div>
      <div style="font-size:0.78rem; color:var(--muted); margin-top:6px;">
        <strong>Latest Location:</strong> ${m.lastSeen ? `${esc(m.lastSeen.zoneName)} via ${esc(m.lastSeen.gateName)} (${esc(m.lastSeen.eventTimeUtc.slice(11, 19))} UTC)` : 'No gate scan yet'}
      </div>
      ${(m.movementHistory && m.movementHistory.length) ? `
        <details style="margin-top:6px; font-size:0.78rem;">
          <summary style="cursor:pointer; color:var(--accent); font-weight:600;">View Full Movement Timeline (${m.movementHistory.length} scans)</summary>
          <div style="margin-top:4px;">
            ${m.movementHistory.map(h => `• ${esc(h.eventTimeUtc.slice(11, 19))} UTC — ${esc(h.zoneName)} (${esc(h.gateName)} / ${esc(h.direction)})`).join('<br>')}
          </div>
        </details>` : ''}
    </div>
  `).join('');
}

async function simulateSingleGateRead() {
  const gateId = document.getElementById('simGateSelect').value;
  const tid = document.getElementById('simTidInput').value.trim();
  const res = await fetch('/api/tracking/raw-reads', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify([{ gateId, tid, rssiDbm: -50, observedAtUtc: new Date().toISOString(), protocol: 'LLRP-UHF-Gen2' }])
  });
  const d = await res.json();
  document.getElementById('simResult').innerHTML =
    `<div class="alert ok">Sent: ${d.received} • Accepted: ${d.accepted} • Blocked/Deduplicated: ${d.deduplicated}</div>`;
  setTimeout(refreshCommandCenter, 450);
}

async function runBurstSim(count) {
  const res = await fetch('/api/simulator/burst', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ eventCount: count })
  });
  const d = await res.json();
  document.getElementById('simResult').innerHTML =
    `<div class="alert ok">Processed <strong>${d.accepted.toLocaleString()}</strong> movements in <strong>${d.elapsedMs} ms</strong> (~<strong>${d.throughputEventsPerSec.toLocaleString()} events/sec</strong>)</div>`;
  setTimeout(refreshCommandCenter, 450);
}

async function toggleSimStream() {
  streamRunning = !streamRunning;
  await fetch('/api/simulator/stream', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ enabled: streamRunning, eventsPerSecond: 250 })
  });
  const btn = document.getElementById('streamToggleBtn');
  btn.textContent = streamRunning ? 'Stop Live Stream' : 'Start Live Stream (250/s)';
  btn.className = streamRunning ? 'danger' : 'success';
}

// ---------- Admin Master Load & Separate List / Add-Edit Views ----------
async function loadAdminAll() {
  const [zonesRes, gatesRes, slotsRes, repRes, usersRes, eventsRes] = await Promise.all([
    fetch('/api/admin/zones'),
    fetch('/api/admin/gates'),
    fetch('/api/admin/slots'),
    fetch('/api/reports/cumulative'),
    fetch('/api/admin/users'),
    fetch('/api/admin/events')
  ]);
  const zones = await zonesRes.json();
  const gates = await gatesRes.json();
  const slots = await slotsRes.json();
  const rep = await repRes.json();
  const users = await usersRes.json();
  const events = await eventsRes.json();

  window._cachedAdminEvents = events;
  window._cachedAdminZones = zones;
  window._cachedAdminGates = gates;
  window._cachedAdminSlots = slots;
  window._cachedAdminUsers = users;

  setGridData('events', events);
  setGridData('zones', zones);
  setGridData('gates', gates);
  setGridData('slots', slots);
  setGridData('users', users);

  const summaryKpisEl = document.getElementById('adminSummaryKpis');
  if (summaryKpisEl) {
    summaryKpisEl.innerHTML = `
      <div class="kpi"><div class="label">Total Registrations</div><div class="val">${rep.totalRegistrations.toLocaleString()}</div><div class="sub">Verified Citizens &amp; NRIs</div></div>
      <div class="kpi"><div class="label">Total Slot Bookings</div><div class="val">${rep.totalBookings.toLocaleString()}</div><div class="sub">Domestic: ${rep.domesticBookings} • NRI: ${rep.nriBookings}</div></div>
      <div class="kpi"><div class="label">Wristband Pool / Active</div><div class="val">${rep.activeWristbands.toLocaleString()} / ${rep.totalWristbandsInPool.toLocaleString()}</div><div class="sub">Returned: ${rep.reusableReturnedCount} • Sanitized: ${rep.sanitizedCount} • Reused: ${rep.totalReuseCycles}</div></div>
      <div class="kpi"><div class="label">Movement Events / Inside</div><div class="val">${rep.totalMovementEvents.toLocaleString()}</div><div class="sub">Live Headcount Inside: ${rep.activeCrowdHeadcount.toLocaleString()}</div></div>
    `;
  }
  document.getElementById('adminSummaryJson').textContent = JSON.stringify(rep, null, 2);
}

// ----- 1. Event Master CRUD (Separate List & Add/Edit Form) -----
function showEventsList() { showMasterListOnly('events'); }

function openEventForm(eventId) {
  document.getElementById('aeFeedback').innerHTML = '';
  const idInput = document.getElementById('aeId');
  if (eventId) {
    const ev = (window._cachedAdminEvents || []).find(x => x.eventId === eventId);
    if (!ev) return;
    document.getElementById('eventsFormTitle').textContent = `Edit Event: ${ev.eventId}`;
    idInput.value = ev.eventId;
    idInput.readOnly = true;
    document.getElementById('aeTitle').value = ev.title;
    document.getElementById('aeDates').value = ev.eventDates;
    document.getElementById('aeFootfall').value = ev.expectedFootfall;
    document.getElementById('aeDesc').value = ev.description;
    document.getElementById('aeVenueName').value = ev.venueName;
    document.getElementById('aeVenueSize').value = ev.venueSize;
    document.getElementById('aeVenueAddr').value = ev.venueAddress;
    document.getElementById('aeVenueHighlights').value = ev.venueHighlights;
    document.getElementById('aeFloorNotes').value = ev.floorPlanNotes;
    document.getElementById('aeArea1').value = ev.eventArea1Name || '';
    document.getElementById('aeArea2').value = ev.eventArea2Name || '';
    document.getElementById('aeArea3').value = ev.eventArea3Name || '';
    document.getElementById('aeFood1').value = ev.foodCounter1Name || '';
    document.getElementById('aeFood2').value = ev.foodCounter2Name || '';
    document.getElementById('aeFood3').value = ev.foodCounter3Name || '';
    document.getElementById('aeFloorImgUrl').value = ev.floorPlanImageUrl || '';
    document.getElementById('aeActive').checked = !!ev.isActive;
  } else {
    document.getElementById('eventsFormTitle').textContent = 'Create New Event, Venue & Floor Plan';
    idInput.readOnly = false;
    ['aeId','aeTitle','aeDates','aeFootfall','aeDesc','aeVenueName','aeVenueSize','aeVenueAddr','aeVenueHighlights','aeFloorNotes','aeArea1','aeArea2','aeArea3','aeFood1','aeFood2','aeFood3','aeFloorImgUrl'].forEach(id => {
      document.getElementById(id).value = '';
    });
    document.getElementById('aeActive').checked = false;
  }
  showMasterFormOnly('events');
}

function handleFloorPlanFile(e) {
  const file = e.target.files && e.target.files[0];
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => { document.getElementById('aeFloorImgUrl').value = reader.result; };
  reader.readAsDataURL(file);
}

async function saveEventMaster() {
  const res = await fetch('/api/admin/events', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      eventId: document.getElementById('aeId').value.trim() || null,
      title: document.getElementById('aeTitle').value.trim(),
      description: document.getElementById('aeDesc').value.trim(),
      eventDates: document.getElementById('aeDates').value.trim(),
      venueName: document.getElementById('aeVenueName').value.trim(),
      venueAddress: document.getElementById('aeVenueAddr').value.trim(),
      venueSize: document.getElementById('aeVenueSize').value.trim(),
      venueHighlights: document.getElementById('aeVenueHighlights').value.trim(),
      expectedFootfall: document.getElementById('aeFootfall').value.trim(),
      floorPlanNotes: document.getElementById('aeFloorNotes').value.trim(),
      floorPlanImageUrl: document.getElementById('aeFloorImgUrl').value.trim() || null,
      isActive: document.getElementById('aeActive').checked,
      eventArea1Name: document.getElementById('aeArea1').value.trim() || null,
      eventArea2Name: document.getElementById('aeArea2').value.trim() || null,
      eventArea3Name: document.getElementById('aeArea3').value.trim() || null,
      foodCounter1Name: document.getElementById('aeFood1').value.trim() || null,
      foodCounter2Name: document.getElementById('aeFood2').value.trim() || null,
      foodCounter3Name: document.getElementById('aeFood3').value.trim() || null
    })
  });
  const d = await res.json();
  if (!res.ok) {
    document.getElementById('aeFeedback').innerHTML = `<div class="alert err">${esc(d.error || 'Failed to save event')}</div>`;
    return;
  }
  await loadAdminAll();
  showEventsList();
  document.getElementById('eventsListFeedback').innerHTML = `<div class="alert ok">Saved Event <strong>${esc(d.title)}</strong> (${esc(d.eventId)})!</div>`;
}

async function activateEvent(eventId) {
  await fetch(`/api/admin/events/${encodeURIComponent(eventId)}/activate`, { method: 'POST' });
  await loadAdminAll();
  document.getElementById('eventsListFeedback').innerHTML = `<div class="alert ok">Event <strong>${esc(eventId)}</strong> is now Active on the public portal.</div>`;
}

async function deleteEventMaster(eventId) {
  if (!confirm(`Delete event "${eventId}"? This action cannot be undone.`)) return;
  const res = await fetch(`/api/admin/events/${encodeURIComponent(eventId)}`, { method: 'DELETE' });
  const d = await res.json();
  document.getElementById('eventsListFeedback').innerHTML = res.ok
    ? `<div class="alert ok">Deleted event <strong>${esc(eventId)}</strong>.</div>`
    : `<div class="alert err">${esc(d.error || 'Unable to delete event')}</div>`;
  loadAdminAll();
}

// ----- 2. Zone Master CRUD (Separate List & Add/Edit Form) -----
function showZonesList() { showMasterListOnly('zones'); }

function openZoneForm(zoneId) {
  document.getElementById('azFeedback').innerHTML = '';
  const idInput = document.getElementById('azId');
  if (zoneId) {
    const z = (window._cachedAdminZones || []).find(x => x.zoneId === zoneId);
    if (!z) return;
    document.getElementById('zonesFormTitle').textContent = `Edit Zone: ${z.zoneId}`;
    idInput.value = z.zoneId;
    idInput.readOnly = true;
    document.getElementById('azName').value = z.name;
    document.getElementById('azCap').value = z.maxCapacity;
    document.getElementById('azWarn').value = z.warningThresholdPct;
    document.getElementById('azCrit').value = z.criticalThresholdPct;
  } else {
    document.getElementById('zonesFormTitle').textContent = 'Create New Venue Zone';
    idInput.value = '';
    idInput.readOnly = false;
    document.getElementById('azName').value = '';
    document.getElementById('azCap').value = 25000;
    document.getElementById('azWarn').value = 75;
    document.getElementById('azCrit').value = 90;
  }
  showMasterFormOnly('zones');
}

async function saveZoneMaster() {
  const res = await fetch('/api/admin/zones', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      zoneId: document.getElementById('azId').value,
      name: document.getElementById('azName').value,
      maxCapacity: Number(document.getElementById('azCap').value),
      warningThresholdPct: Number(document.getElementById('azWarn').value),
      criticalThresholdPct: Number(document.getElementById('azCrit').value),
      entryStopped: false
    })
  });
  if (!res.ok) {
    document.getElementById('azFeedback').innerHTML = `<div class="alert err">Failed to save zone</div>`;
    return;
  }
  await loadAdminAll();
  showZonesList();
  document.getElementById('zonesListFeedback').innerHTML = `<div class="alert ok">Zone master saved!</div>`;
}

async function deleteZoneMaster(zoneId) {
  if (!confirm(`Delete zone "${zoneId}"?`)) return;
  const res = await fetch(`/api/admin/zones/${encodeURIComponent(zoneId)}`, { method: 'DELETE' });
  const d = await res.json();
  document.getElementById('zonesListFeedback').innerHTML = res.ok
    ? `<div class="alert ok">Deleted zone <strong>${esc(zoneId)}</strong>.</div>`
    : `<div class="alert err">${esc(d.error || 'Failed to delete zone')}</div>`;
  loadAdminAll();
}

// ----- 3. RFID Gate Master CRUD (Separate List & Add/Edit Form) -----
function showGatesList() { showMasterListOnly('gates'); }

function openGateForm(gateId) {
  document.getElementById('gatesFormFeedback').innerHTML = '';
  const idInput = document.getElementById('agId');
  if (gateId) {
    const gt = (window._cachedAdminGates || []).find(x => x.gateId === gateId);
    if (!gt) return;
    document.getElementById('gatesFormTitle').textContent = `Edit RFID Gate: ${gt.gateId}`;
    idInput.value = gt.gateId;
    idInput.readOnly = true;
    document.getElementById('agZone').value = gt.zoneId;
    document.getElementById('agName').value = gt.name;
    document.getElementById('agDir').value = (gt.defaultDirection === 1 || gt.defaultDirection === 'Out') ? '1' : '0';
    document.getElementById('agProto').value = gt.readerProtocol || 'LLRP-UHF-Gen2';
  } else {
    document.getElementById('gatesFormTitle').textContent = 'Create New RFID Gate Portal';
    idInput.value = '';
    idInput.readOnly = false;
    document.getElementById('agZone').value = 'Z-SANCTUM';
    document.getElementById('agName').value = '';
    document.getElementById('agDir').value = '0';
    document.getElementById('agProto').value = 'LLRP-UHF-Gen2';
  }
  showMasterFormOnly('gates');
}

async function saveGateMaster() {
  const res = await fetch('/api/admin/gates', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      gateId: document.getElementById('agId').value,
      zoneId: document.getElementById('agZone').value,
      name: document.getElementById('agName').value,
      defaultDirection: Number(document.getElementById('agDir').value),
      readerProtocol: document.getElementById('agProto').value.trim() || 'LLRP-UHF-Gen2'
    })
  });
  if (!res.ok) {
    document.getElementById('gatesFormFeedback').innerHTML = `<div class="alert err">Failed to save RFID Gate</div>`;
    return;
  }
  await loadAdminAll();
  showGatesList();
  document.getElementById('gatesListFeedback').innerHTML = `<div class="alert ok">RFID Gate saved!</div>`;
}

async function deleteGateMaster(gateId) {
  if (!confirm(`Delete RFID Gate "${gateId}"?`)) return;
  const res = await fetch(`/api/admin/gates/${encodeURIComponent(gateId)}`, { method: 'DELETE' });
  const d = await res.json();
  document.getElementById('gatesListFeedback').innerHTML = res.ok
    ? `<div class="alert ok">Deleted RFID Gate <strong>${esc(gateId)}</strong>.</div>`
    : `<div class="alert err">${esc(d.error || 'Failed to delete RFID Gate')}</div>`;
  loadAdminAll();
}

// ----- 4. Time Slot Master CRUD (Separate List & Add/Edit Form) -----
function showSlotsList() { showMasterListOnly('slots'); }

function openSlotForm(slotId) {
  document.getElementById('slotsFormFeedback').innerHTML = '';
  const idInput = document.getElementById('asId');
  const today = new Date(Date.now() + 5.5 * 3600 * 1000).toISOString().slice(0, 10);
  if (slotId) {
    const s = (window._cachedAdminSlots || []).find(x => x.slotId === slotId);
    if (!s) return;
    document.getElementById('slotsFormTitle').textContent = `Edit Time Slot: ${s.slotId}`;
    idInput.value = s.slotId;
    idInput.readOnly = true;
    document.getElementById('asDate').value = s.visitDate;
    document.getElementById('asLabel').value = s.windowLabel;
    document.getElementById('asGate').value = s.gateCode;
    document.getElementById('asCap').value = s.totalCapacity;
  } else {
    document.getElementById('slotsFormTitle').textContent = 'Create New Time Slot';
    idInput.value = '';
    idInput.readOnly = false;
    document.getElementById('asDate').value = today;
    document.getElementById('asLabel').value = '21:00 - 23:00';
    document.getElementById('asGate').value = 'GATE-A';
    document.getElementById('asCap').value = 200000;
  }
  showMasterFormOnly('slots');
}

async function saveSlotMaster() {
  const res = await fetch('/api/admin/slots', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      slotId: document.getElementById('asId').value,
      visitDate: document.getElementById('asDate').value,
      windowLabel: document.getElementById('asLabel').value,
      gateCode: document.getElementById('asGate').value,
      totalCapacity: Number(document.getElementById('asCap').value)
    })
  });
  if (!res.ok) {
    document.getElementById('slotsFormFeedback').innerHTML = `<div class="alert err">Failed to save time slot</div>`;
    return;
  }
  loadCounterSlots();
  await loadAdminAll();
  showSlotsList();
  document.getElementById('slotsListFeedback').innerHTML = `<div class="alert ok">Time Slot saved!</div>`;
}

async function deleteSlotMaster(slotId) {
  if (!confirm(`Delete Time Slot "${slotId}"?`)) return;
  const res = await fetch(`/api/admin/slots/${encodeURIComponent(slotId)}`, { method: 'DELETE' });
  const d = await res.json();
  document.getElementById('slotsListFeedback').innerHTML = res.ok
    ? `<div class="alert ok">Deleted Time Slot <strong>${esc(slotId)}</strong>.</div>`
    : `<div class="alert err">${esc(d.error || 'Failed to delete Time Slot')}</div>`;
  loadCounterSlots();
  loadAdminAll();
}

// ----- 5. Staff User CRUD (Separate List & Add/Edit Form) -----
function showUsersList() { showMasterListOnly('users'); }

function openUserForm(loginId) {
  document.getElementById('userAdminFeedback').innerHTML = '';
  const idInput = document.getElementById('auId');
  const passLabel = document.getElementById('auPassLabel');
  if (loginId) {
    const u = (window._cachedAdminUsers || []).find(x => x.loginId === loginId);
    if (!u) return;
    document.getElementById('usersFormTitle').textContent = `Edit Staff User: ${u.loginId}`;
    idInput.value = u.loginId;
    idInput.readOnly = true;
    document.getElementById('auName').value = u.fullName;
    const roleIdx = typeof u.role === 'number' ? u.role : ['CounterOperator', 'CommandCenter', 'AdminDpo'].indexOf(u.role);
    document.getElementById('auRole').value = String(Math.max(0, roleIdx));
    document.getElementById('auPass').value = '';
    passLabel.textContent = 'New Password (leave blank to keep current)';
  } else {
    document.getElementById('usersFormTitle').textContent = 'Create New Staff User';
    idInput.value = '';
    idInput.readOnly = false;
    document.getElementById('auName').value = '';
    document.getElementById('auRole').value = '0';
    document.getElementById('auPass').value = '';
    passLabel.textContent = 'Password (min 6 chars)';
  }
  showMasterFormOnly('users');
}

async function createStaffUser() {
  const res = await fetch('/api/admin/users', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      loginId: document.getElementById('auId').value.trim(),
      fullName: document.getElementById('auName').value.trim(),
      role: Number(document.getElementById('auRole').value),
      password: document.getElementById('auPass').value
    })
  });
  const d = await res.json();
  if (!res.ok) {
    document.getElementById('userAdminFeedback').innerHTML = `<div class="alert err">${esc(d.error || 'Failed to save staff user')}</div>`;
    return;
  }
  await loadAdminAll();
  showUsersList();
  document.getElementById('usersListFeedback').innerHTML = `<div class="alert ok">Saved credentials for <strong>${esc(d.loginId)}</strong>!</div>`;
}

async function toggleUserActive(loginId, isActive) {
  await fetch(`/api/admin/users/${encodeURIComponent(loginId)}/status`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ isActive })
  });
  loadAdminAll();
}

async function deleteStaffUser(loginId) {
  if (!confirm(`Delete staff account "${loginId}"?`)) return;
  const res = await fetch(`/api/admin/users/${encodeURIComponent(loginId)}`, { method: 'DELETE' });
  const d = await res.json();
  document.getElementById('usersListFeedback').innerHTML = res.ok
    ? `<div class="alert ok">Deleted staff account <strong>${esc(loginId)}</strong>.</div>`
    : `<div class="alert err">${esc(d.error || 'Failed to delete staff account')}</div>`;
  loadAdminAll();
}

// ----- Batch Provisioning & DPDP Compliance -----
async function provisionBatch() {
  const res = await fetch('/api/admin/wristbands/batch', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      batchId: document.getElementById('abBatch').value,
      count: Number(document.getElementById('abCount').value)
    })
  });
  const d = await res.json();
  document.getElementById('batchFeedback').innerHTML = `<div class="alert ok">Added <strong>${d.added}</strong> waterproof wristbands to InStock pool.</div>`;
  loadWristbands();
}

async function loadDpdpPanel() {
  const [noticeRes, dspmRes, vaultRes, auditRes] = await Promise.all([
    fetch('/api/dpdp/notice?lang=en'),
    fetch('/api/dpdp/dspm-map'),
    fetch('/api/dpdp/vault'),
    fetch('/api/dpdp/audits?limit=250')
  ]);
  const notice = await noticeRes.json();
  const dspm = await dspmRes.json();
  const vault = await vaultRes.json();
  const audits = await auditRes.json();

  document.getElementById('laymanDpdpList').innerHTML = (notice.laymanHighlights || []).map(h => `<li>${esc(h)}</li>`).join('');
  setGridData('dspm', dspm);
  setGridData('vault', vault);
  setGridData('audit', audits);
}

async function submitDsr() {
  const typeMap = { Access: 0, Correction: 1, Erasure: 2, ConsentWithdraw: 3 };
  const res = await fetch('/api/dpdp/dsr', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      personTokenId: document.getElementById('dsrTokenId').value.trim(),
      requestType: typeMap[document.getElementById('dsrType').value],
      details: 'DPO / Principal Request',
      newPhone: document.getElementById('dsrNewPhone').value.trim() || null,
      newEmail: null
    })
  });
  const data = await res.json();
  document.getElementById('dsrResult').innerHTML = res.ok
    ? `<pre class="mono alert ok" style="max-height:140px; overflow:auto;">${esc(JSON.stringify(data, null, 2))}</pre>`
    : `<div class="alert err">${esc(data.error)}</div>`;
  loadDpdpPanel();
}

async function purgeAllPostEventPii() {
  const res = await fetch('/api/dpdp/purge', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ reason: 'POST_EVENT_PURGE_ALL' })
  });
  const data = await res.json();
  document.getElementById('dsrResult').innerHTML =
    `<div class="alert ok">Erased <strong>${data.purgedRecords}</strong> personal records. Cumulative crowd reports remain 100% intact!</div>`;
  loadDpdpPanel();
}

function connectLiveSse() {
  const badge = document.getElementById('liveStreamBadge');
  const es = new EventSource('/api/tracking/stream');
  es.onopen = () => { badge.textContent = 'Live Telemetry: Connected'; };
  es.onmessage = ev => {
    const zones = JSON.parse(ev.data);
    const mapPanel = document.getElementById('tab-command-map');
    if (mapPanel && mapPanel.classList.contains('active')) {
      renderZoneMapCards(zones);
    }
  };
  es.onerror = () => { badge.textContent = 'Live Telemetry: Reconnecting...'; };
}

(async () => {
  const ok = await initAuthSession();
  if (!ok) return;
  fillCounterAadhaar();
  if (currentUser.role === 'AdminDpo' || currentUser.role === 'CounterOperator') {
    loadCounterSlots();
    loadRecentBookings();
    loadWristbands();
  }
  if (currentUser.role === 'AdminDpo' || currentUser.role === 'CommandCenter') {
    connectLiveSse();
  }
})();
