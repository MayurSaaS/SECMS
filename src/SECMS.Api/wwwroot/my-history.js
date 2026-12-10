let historyCaptchaId = '';

async function loadHistoryCaptcha() {
  const res = await fetch('/api/public/captcha');
  const data = await res.json();
  historyCaptchaId = data.challengeId;
  document.getElementById('hCaptchaSvg').innerHTML = data.svg;
  document.getElementById('hCaptchaAnswer').value = '';
}

async function lookupMyHistory() {
  const fb = document.getElementById('historyFeedback');
  const out = document.getElementById('historyResults');
  fb.innerHTML = '';
  out.innerHTML = '';

  const res = await fetch('/api/public/my-history', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      mobileNumber: document.getElementById('hMobile').value.trim(),
      email: document.getElementById('hEmail').value.trim(),
      captchaChallengeId: historyCaptchaId,
      captchaAnswer: document.getElementById('hCaptchaAnswer').value.trim()
    })
  });

  const data = await res.json();
  loadHistoryCaptcha();

  if (!res.ok) {
    fb.innerHTML = `<div class="alert err">${data.error || 'Could not retrieve history.'}</div>`;
    return;
  }

  fb.innerHTML = `<div class="alert ok">Verified! Found <strong>${data.count}</strong> matching registration profile(s).</div>`;

  out.innerHTML = (data.profiles || []).map(p => {
    const v = p.visitor;
    const latestBooking = (p.bookings || [])[0];
    const timelineHtml = (p.timeline || []).map(t => `
      <div class="timeline-entry">
        <div class="row" style="justify-content:space-between;">
          <strong>${t.title}</strong>
          <span class="pill">${t.activityType} • ${new Date(t.timestampUtc).toLocaleString()}</span>
        </div>
        <div style="font-size:0.82rem; color:var(--muted); margin-top:4px;">${t.detail}</div>
      </div>`).join('');

    const bandsHtml = (p.wristbands || []).length === 0
      ? `<div class="alert info">No RFID wristband issued yet. Present your QR pass at any counter to receive your wristband.</div>`
      : (p.wristbands || []).map(w => `
          <div class="alert info">
            <strong>Wristband ${w.tid}</strong> (${w.waterproofRating}) • Status: <strong>${w.currentStatus}</strong> • Counter: ${w.counterId}
          </div>`).join('');

    return `
      <div class="card" style="background:#f8fafc; margin-top:14px;">
        <div class="grid-2">
          <div>
            <h3>Visitor Profile &amp; Wristband Status</h3>
            <table>
              <tr><th>Full Name</th><td>${v.fullName} (${v.gender})</td></tr>
              <tr><th>Masked ID</th><td class="mono">${v.maskedIdentifier} (${v.countryCode})</td></tr>
              <tr><th>Mobile &amp; Email</th><td>${v.phoneNumber} • ${v.email || '—'}</td></tr>
              <tr><th>Emergency Contact</th><td>${v.emergencyContactName} (${v.emergencyContactPhone})</td></tr>
              <tr><th>Blood Group &amp; Medical</th><td><span class="pill crit">${v.bloodGroup || 'Unknown'}</span> • ${v.medicalHistory || 'None reported'}</td></tr>
              <tr><th>Family / Group</th><td><strong>${v.groupId || '—'}</strong> (${v.groupName || 'Individual'})</td></tr>
            </table>
            <div class="mt-12">${bandsHtml}</div>
          </div>
          <div>
            ${latestBooking ? `
              <h3>Latest Slot Pass (${latestBooking.bookingId})</h3>
              <div class="qr-preview">
                ${latestBooking.qrSvg}
                <div class="mono">${latestBooking.visitDate} • ${latestBooking.slotId} • ${latestBooking.gateCode} (${latestBooking.status})</div>
              </div>` : ''}
          </div>
        </div>

        <h3 class="mt-18">Complete Chronological Activity Log (Registration → Gate Movements)</h3>
        <div class="timeline-list">${timelineHtml}</div>
      </div>
    `;
  }).join('');
}

loadHistoryCaptcha();
