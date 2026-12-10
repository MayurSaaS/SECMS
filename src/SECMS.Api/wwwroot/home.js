let cachedEventData = null;
let cachedZones = [];

function escSvg(val, fallback) {
  return (val || fallback || '').replace(/[<>&"]/g, '');
}

function buildArchitecturalFloorPlanSvg(zones, ev) {
  const safeVenue = escSvg(ev && ev.venueName, 'Venue Floor Plan');
  const ea1 = escSvg(ev && ev.eventArea1Name, 'Main Stage & Keynote Arena');
  const ea2 = escSvg(ev && ev.eventArea2Name, 'Tech Pods & Innovation Hub');
  const ea3 = escSvg(ev && ev.eventArea3Name, 'Cultural & Networking Arena');
  const fc1 = escSvg(ev && ev.foodCounter1Name, 'North Refreshment & Water Court');
  const fc2 = escSvg(ev && ev.foodCounter2Name, 'Central Dining & Beverage Plaza');
  const fc3 = escSvg(ev && ev.foodCounter3Name, 'South Food & Rest Court');
  const zoneMap = {};
  (zones || []).forEach(z => { zoneMap[z.zoneId] = z; });

  const capText = (id, fallback) => {
    const z = zoneMap[id];
    if (!z) return fallback;
    const st = z.entryStopped ? ' • HOLD' : ' • OPEN';
    return `${id} • Cap: ${Number(z.maxCapacity).toLocaleString()}${st}`;
  };

  return `
    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1120 715" style="background:#ffffff; width:100%; height:auto;">
      <defs>
        <pattern id="fpGrid" width="24" height="24" patternUnits="userSpaceOnUse">
          <path d="M 24 0 L 0 0 0 24" fill="none" stroke="#e2e8f0" stroke-width="0.7"/>
        </pattern>
        <marker id="flowArrow" markerWidth="10" markerHeight="10" refX="8" refY="3.5" orient="auto">
          <polygon points="0 0, 9 3.5, 0 7" fill="#013D79" />
        </marker>
        <marker id="exitArrow" markerWidth="10" markerHeight="10" refX="8" refY="3.5" orient="auto">
          <polygon points="0 0, 9 3.5, 0 7" fill="#EF4023" />
        </marker>
      </defs>

      <!-- Architectural Grid Canvas -->
      <rect width="1120" height="715" fill="url(#fpGrid)" />
      <rect x="48" y="54" width="1024" height="568" rx="12" fill="rgba(255,255,255,0.85)" stroke="#64748b" stroke-width="1.8" stroke-dasharray="7 4"/>

      <!-- NORTH / SOUTH / EAST / WEST DIRECTION BANNERS (Zero Overlap) -->
      <rect x="330" y="14" width="460" height="28" rx="14" fill="#013D79"/>
      <text x="560" y="33" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="12.5" font-weight="800" fill="#ffffff">
        ▲ NORTH — MAIN ENTRY &amp; COUNTER APPROACH SIDE
      </text>

      <rect x="320" y="636" width="480" height="28" rx="14" fill="#EF4023"/>
      <text x="560" y="655" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="12.5" font-weight="800" fill="#ffffff">
        ▼ SOUTH — LAST EXIT &amp; WRISTBAND RETURN DROP-OFF SIDE
      </text>

      <g transform="translate(22, 338) rotate(-90)">
        <rect x="-145" y="-13" width="290" height="26" rx="13" fill="#334155"/>
        <text x="0" y="4" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="12" font-weight="800" fill="#ffffff">
          ▲ WEST — SECURITY &amp; MEDICAL SIDE
        </text>
      </g>

      <g transform="translate(1098, 338) rotate(90)">
        <rect x="-155" y="-13" width="310" height="26" rx="13" fill="#0f766e"/>
        <text x="0" y="4" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="12" font-weight="800" fill="#ffffff">
          ▲ EAST — EXHIBITION &amp; SANCTUM SIDE
        </text>
      </g>

      <!-- Crisp Readable Compass Rose (Top Right, Zero Text Collision) -->
      <g transform="translate(1022, 108)">
        <circle cx="0" cy="0" r="36" fill="#ffffff" stroke="#013D79" stroke-width="2"/>
        <circle cx="0" cy="0" r="20" fill="#f8fafc" stroke="#cbd5e1" stroke-width="1"/>
        <!-- Inner Star Needles (Radius 15, clear of N/S/E/W letters) -->
        <polygon points="0,-15 4,-3 0,-5 -4,-3" fill="#EF4023"/>
        <polygon points="0,15 4,3 0,5 -4,3" fill="#64748b"/>
        <polygon points="15,0 3,4 5,0 3,-4" fill="#013D79"/>
        <polygon points="-15,0 -3,4 -5,0 -3,-4" fill="#64748b"/>
        <circle cx="0" cy="0" r="2.5" fill="#013D79"/>
        <!-- Clean Outer Cardinal Letters -->
        <text x="0" y="-21" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="11.5" font-weight="800" fill="#EF4023">N</text>
        <text x="0" y="31" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="11" font-weight="800" fill="#334155">S</text>
        <text x="27" y="4" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="11" font-weight="800" fill="#013D79">E</text>
        <text x="-27" y="4" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="11" font-weight="800" fill="#334155">W</text>
      </g>

      <!-- ROW 1 (NORTH SIDE): 1. Registration & Wristband Counter -> 2. Event Entry Area -> 3. Holding & Security Lounge -->
      <rect x="68" y="72" width="275" height="106" rx="10" fill="#eff6ff" stroke="#0B71B9" stroke-width="2.2"/>
      <rect x="78" y="80" width="64" height="20" rx="10" fill="#0B71B9"/>
      <text x="110" y="94" text-anchor="middle" font-size="10.5" font-weight="800" fill="#ffffff">STEP 1</text>
      <text x="205" y="118" text-anchor="middle" font-size="13.5" font-weight="800" fill="#013D79">Wristband Issue &amp;</text>
      <text x="205" y="136" text-anchor="middle" font-size="13.5" font-weight="800" fill="#013D79">Registration Counter Entry Area</text>
      <text x="205" y="158" text-anchor="middle" font-family="Consolas, monospace" font-size="10.5" fill="#334155">North-West Approach • QR Scan &amp; Walk-In</text>

      <rect x="382" y="72" width="248" height="106" rx="10" fill="#f3e8ff" stroke="#7e22ce" stroke-width="2.2"/>
      <rect x="392" y="80" width="64" height="20" rx="10" fill="#7e22ce"/>
      <text x="424" y="94" text-anchor="middle" font-size="10.5" font-weight="800" fill="#ffffff">STEP 2</text>
      <text x="506" y="122" text-anchor="middle" font-size="14" font-weight="800" fill="#4c1d95">Event Entry Area</text>
      <text x="506" y="142" text-anchor="middle" font-size="11.5" font-weight="600" fill="#6b21a8">Main UHF RFID Entry Portals</text>
      <text x="506" y="162" text-anchor="middle" font-family="Consolas, monospace" font-size="10.5" fill="#334155">${capText('Z-ENTRY', 'Z-ENTRY • Cap: 50,000')}</text>

      <rect x="668" y="72" width="295" height="106" rx="10" fill="#e0f2fe" stroke="#0284c7" stroke-width="2.2"/>
      <rect x="678" y="80" width="64" height="20" rx="10" fill="#0284c7"/>
      <text x="710" y="94" text-anchor="middle" font-size="10.5" font-weight="800" fill="#ffffff">STEP 3</text>
      <text x="815" y="122" text-anchor="middle" font-size="14" font-weight="800" fill="#0c4a6e">Holding &amp; Security Lounge</text>
      <text x="815" y="142" text-anchor="middle" font-size="11.5" font-weight="600" fill="#0369a1">Baggage Check &amp; Queue Buffer</text>
      <text x="815" y="162" text-anchor="middle" font-family="Consolas, monospace" font-size="10.5" fill="#334155">${capText('Z-HOLDING', 'Z-HOLDING • Cap: 35,000')}</text>

      <!-- WEST WING: Medical & Assistance Wing -->
      <rect x="68" y="218" width="205" height="260" rx="10" fill="#fef2f2" stroke="#EF4023" stroke-width="2.2"/>
      <circle cx="170" cy="264" r="22" fill="#EF4023"/>
      <rect x="166" y="252" width="8" height="24" fill="#ffffff" rx="1"/>
      <rect x="158" y="260" width="24" height="8" fill="#ffffff" rx="1"/>
      <text x="170" y="314" text-anchor="middle" font-size="14" font-weight="800" fill="#991b1b">Medical &amp;</text>
      <text x="170" y="333" text-anchor="middle" font-size="14" font-weight="800" fill="#991b1b">Assistance Wing</text>
      <text x="170" y="357" text-anchor="middle" font-size="11.5" fill="#7f1d1d">First Aid, Ambulance &amp;</text>
      <text x="170" y="374" text-anchor="middle" font-size="11.5" fill="#7f1d1d">Lost &amp; Found Helpdesk</text>
      <text x="170" y="402" text-anchor="middle" font-family="Consolas, monospace" font-size="10.5" fill="#334155">${capText('Z-MEDICAL', 'Z-MEDICAL • Cap: 5,000')}</text>
      <text x="170" y="460" text-anchor="middle" font-size="10.5" font-weight="700" fill="#991b1b">WEST SIDE ACCESS</text>

      <!-- CENTER CORRIDOR: Event Areas 1, 2, 3 + Food Counters 1, 2, 3 -->
      <rect x="305" y="218" width="248" height="76" rx="8" fill="#f0fdf4" stroke="#14A850" stroke-width="2"/>
      <text x="429" y="248" text-anchor="middle" font-size="13.5" font-weight="800" fill="#065f46">Event Area 1</text>
      <text x="429" y="269" text-anchor="middle" font-size="11.5" font-weight="600" fill="#047857">${ea1}</text>

      <rect x="572" y="218" width="208" height="76" rx="8" fill="#fffbeb" stroke="#d97706" stroke-width="2"/>
      <text x="676" y="248" text-anchor="middle" font-size="13.5" font-weight="800" fill="#92400e">Food Counters 1</text>
      <text x="676" y="269" text-anchor="middle" font-size="11" font-weight="600" fill="#b45309">${fc1}</text>

      <rect x="305" y="310" width="248" height="76" rx="8" fill="#f0fdf4" stroke="#14A850" stroke-width="2"/>
      <text x="429" y="340" text-anchor="middle" font-size="13.5" font-weight="800" fill="#065f46">Event Area 2</text>
      <text x="429" y="361" text-anchor="middle" font-size="11.5" font-weight="600" fill="#047857">${ea2}</text>

      <rect x="572" y="310" width="208" height="76" rx="8" fill="#fffbeb" stroke="#d97706" stroke-width="2"/>
      <text x="676" y="340" text-anchor="middle" font-size="13.5" font-weight="800" fill="#92400e">Food Counters 2</text>
      <text x="676" y="361" text-anchor="middle" font-size="11" font-weight="600" fill="#b45309">${fc2}</text>

      <rect x="305" y="402" width="248" height="76" rx="8" fill="#f0fdf4" stroke="#14A850" stroke-width="2"/>
      <text x="429" y="432" text-anchor="middle" font-size="13.5" font-weight="800" fill="#065f46">Event Area 3</text>
      <text x="429" y="453" text-anchor="middle" font-size="11.5" font-weight="600" fill="#047857">${ea3}</text>

      <rect x="572" y="402" width="208" height="76" rx="8" fill="#fffbeb" stroke="#d97706" stroke-width="2"/>
      <text x="676" y="432" text-anchor="middle" font-size="13.5" font-weight="800" fill="#92400e">Food Counters 3</text>
      <text x="676" y="453" text-anchor="middle" font-size="11" font-weight="600" fill="#b45309">${fc3}</text>

      <!-- EAST WING: Exhibition & Heritage Pavilion + Sanctum Hall -->
      <rect x="812" y="218" width="242" height="140" rx="10" fill="#fefce8" stroke="#eab308" stroke-width="2.2"/>
      <text x="933" y="266" text-anchor="middle" font-size="14" font-weight="800" fill="#854d0e">Exhibition &amp;</text>
      <text x="933" y="286" text-anchor="middle" font-size="14" font-weight="800" fill="#854d0e">Heritage Pavilion</text>
      <text x="933" y="311" text-anchor="middle" font-size="11.5" fill="#713f12">East Showcase Halls</text>
      <text x="933" y="336" text-anchor="middle" font-family="Consolas, monospace" font-size="10.5" fill="#334155">${capText('Z-EXPO', 'Z-EXPO • Cap: 30,000')}</text>

      <rect x="812" y="376" width="242" height="218" rx="10" fill="#e0f2fe" stroke="#013D79" stroke-width="2.4"/>
      <rect x="822" y="386" width="108" height="20" rx="10" fill="#013D79"/>
      <text x="876" y="400" text-anchor="middle" font-size="10.5" font-weight="800" fill="#ffffff">MAIN HALL</text>
      <text x="933" y="460" text-anchor="middle" font-size="16" font-weight="800" fill="#013D79">Sanctum Hall</text>
      <text x="933" y="482" text-anchor="middle" font-size="11.5" font-weight="600" fill="#0369a1">Main Event / Convention Hall</text>
      <text x="933" y="508" text-anchor="middle" font-family="Consolas, monospace" font-size="10.5" fill="#334155">${capText('Z-SANCTUM', 'Z-SANCTUM • Cap: 25,000')}</text>
      <text x="933" y="574" text-anchor="middle" font-size="10.5" font-weight="700" fill="#013D79">SOUTH-EAST WING</text>

      <!-- SOUTH SIDE: Last Exit & Wristband Return Collection -->
      <rect x="68" y="510" width="712" height="84" rx="10" fill="#ecfdf5" stroke="#14A850" stroke-width="2.4"/>
      <rect x="80" y="520" width="94" height="22" rx="11" fill="#EF4023"/>
      <text x="127" y="535" text-anchor="middle" font-size="10.5" font-weight="800" fill="#ffffff">FINAL EXIT</text>
      <text x="435" y="546" text-anchor="middle" font-size="15.5" font-weight="800" fill="#065f46">Last Exit &amp; Wristband Return Collection</text>
      <text x="435" y="568" text-anchor="middle" font-size="11.5" fill="#047857">South Gate Drop Boxes • Waterproof IP68 Band Collection for UV-C Sanitization &amp; Reuse</text>
      <text x="435" y="586" text-anchor="middle" font-family="Consolas, monospace" font-size="10.5" fill="#334155">${capText('Z-EXIT', 'Z-EXIT • Cap: 40,000')}</text>

      <!-- DIRECTIONAL FLOW ARROWS -->
      <line x1="343" y1="125" x2="378" y2="125" stroke="#013D79" stroke-width="2.5" marker-end="url(#flowArrow)"/>
      <line x1="630" y1="125" x2="664" y2="125" stroke="#013D79" stroke-width="2.5" marker-end="url(#flowArrow)"/>
      <path d="M 740 178 L 740 198 L 429 198 L 429 214" fill="none" stroke="#013D79" stroke-width="2.3" stroke-dasharray="5 3" marker-end="url(#flowArrow)"/>
      <path d="M 885 178 L 885 198 L 933 198 L 933 214" fill="none" stroke="#013D79" stroke-width="2.3" stroke-dasharray="5 3" marker-end="url(#flowArrow)"/>
      <line x1="429" y1="294" x2="429" y2="306" stroke="#013D79" stroke-width="2" marker-end="url(#flowArrow)"/>
      <line x1="429" y1="386" x2="429" y2="398" stroke="#013D79" stroke-width="2" marker-end="url(#flowArrow)"/>
      <line x1="429" y1="478" x2="429" y2="506" stroke="#EF4023" stroke-width="2.5" marker-end="url(#exitArrow)"/>
      <line x1="933" y1="358" x2="933" y2="372" stroke="#013D79" stroke-width="2.2" marker-end="url(#flowArrow)"/>
      <path d="M 812 552 L 784 552" fill="none" stroke="#EF4023" stroke-width="2.6" marker-end="url(#exitArrow)"/>
      <line x1="305" y1="256" x2="277" y2="256" stroke="#EF4023" stroke-width="2" stroke-dasharray="4 3" marker-end="url(#exitArrow)"/>

      <!-- Legend Strip (Clear spacing below South banner) -->
      <rect x="48" y="676" width="1024" height="28" rx="6" fill="#f8fafc" stroke="#cbd5e1" stroke-width="1"/>
      <text x="560" y="694" text-anchor="middle" font-family="Segoe UI, sans-serif" font-size="11.5" font-weight="700" fill="#1e293b">
        Flow Guide: Enter NORTH (Step 1 Counter → Step 2 Entry → Step 3 Holding) → Visit WEST (Medical), CENTER (Event Areas 1–3 &amp; Food 1–3), EAST (Exhibition &amp; Sanctum Hall) → Exit SOUTH (Wristband Return)
      </text>
    </svg>
  `;
}

function renderFloorPlan(containerId, ev, zones) {
  const el = document.getElementById(containerId);
  if (!el) return;
  if (ev && ev.floorPlanImageUrl) {
    el.innerHTML = `<img src="${ev.floorPlanImageUrl}" alt="Venue Floor Plan" />`;
  } else {
    el.innerHTML = buildArchitecturalFloorPlanSvg(zones, ev);
  }
}

function openFloorPlanModal() {
  document.getElementById('modalFloorTitle').textContent =
    cachedEventData ? `${cachedEventData.venueName} — Venue Floor Plan` : 'Venue Floor Plan';
  document.getElementById('modalFloorNotes').textContent =
    cachedEventData ? cachedEventData.floorPlanNotes : '';
  renderFloorPlan('modalFloorPlanCanvas', cachedEventData, cachedZones);
  document.getElementById('floorPlanModal').classList.add('open');
}

function closeFloorPlanModal() {
  document.getElementById('floorPlanModal').classList.remove('open');
}

async function loadPublicOverview() {
  const res = await fetch('/api/public/overview');
  if (!res.ok) return;
  const data = await res.json();

  const ev = data.activeEvent;
  cachedEventData = ev;
  cachedZones = data.zones || [];

  if (ev) {
    document.getElementById('evTitle').textContent = ev.title;
    document.getElementById('evDesc').textContent = ev.description;
    document.getElementById('evDates').textContent = ev.eventDates;
    document.getElementById('evVenueAddress').textContent = ev.venueAddress || ev.venueName;
    document.getElementById('evVenueSize').textContent = ev.venueSize;
    document.getElementById('evFootfall').textContent = ev.expectedFootfall;
    document.getElementById('evVenueName').textContent = ev.venueName;
    document.getElementById('evVenueHighlights').textContent = ev.venueHighlights;
  }

  renderFloorPlan('floorPlanPreviewWrap', ev, cachedZones);

  document.getElementById('overviewDate').textContent = `Date: ${data.visitDate}`;
  document.getElementById('publicPrivacyList').innerHTML = (data.privacyHighlights || [])
    .map(h => `<li>${h}</li>`).join('');

  const slots = data.slots || [];
  const zones = data.zones || [];

  const heroSlots = document.getElementById('heroSlotsCount');
  const heroZones = document.getElementById('heroZonesOpen');
  if (heroSlots) heroSlots.textContent = `${slots.length} Windows`;
  if (heroZones) heroZones.textContent = `${zones.filter(z => !z.entryStopped).length} / ${zones.length}`;

  document.getElementById('publicSlotsBody').innerHTML = slots.map(s => `
    <tr>
      <td><strong>${s.windowLabel}</strong></td>
      <td class="mono">${s.gateCode}</td>
      <td><span class="pill ok">${s.remainingCapacity.toLocaleString()} available</span></td>
    </tr>`).join('');

  document.getElementById('publicZonesStatus').innerHTML = zones.map(z => `
    <div class="row" style="justify-content:space-between; padding:7px 0; border-bottom:1px solid #e2e8f0;">
      <span><strong>${z.zoneName}</strong></span>
      <span class="pill ${z.entryStopped ? 'crit' : 'ok'}">${z.status}</span>
    </div>`).join('');
}

loadPublicOverview();
