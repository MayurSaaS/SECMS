let captchaChallengeId = '';
let mobileOtpToken = '';
let emailOtpToken = '';
let mobileVerified = false;
let emailVerified = false;

function goToStep(stepNum) {
  if (stepNum === 5 && document.getElementById('tabStep5').style.display === 'none') {
    return;
  }
  document.querySelectorAll('.tab-btn[data-step]').forEach(btn => {
    btn.classList.toggle('active', Number(btn.dataset.step) === stepNum);
  });
  for (let i = 1; i <= 5; i++) {
    const panel = document.getElementById(`step-${i}`);
    if (panel) panel.classList.toggle('active', i === stepNum);
  }
}

function initDates() {
  const today = new Date(Date.now() + 5.5 * 3600 * 1000).toISOString().slice(0, 10);
  document.getElementById('visitDate').value = today;
}

function onIdTypeChange() {
  const type = document.getElementById('idType').value;
  const method = document.getElementById('verifyMethod');
  const label = document.getElementById('idLabel');
  if (type === 'AadhaarUid') {
    label.textContent = '12-Digit Aadhaar UID (or Offline e-KYC XML)';
    method.innerHTML = `
      <option value="AadhaarSandboxOtp">Aadhaar Verhoeff + Sandbox Check</option>
      <option value="AadhaarOfflineXml">UIDAI Offline e-KYC XML</option>`;
    document.getElementById('countryCode').value = 'IND';
  } else {
    label.textContent = 'Passport Number (or 2-Line ICAO 9303 MRZ)';
    method.innerHTML = `
      <option value="PassportSandbox">Passport Sandbox Validator</option>
      <option value="PassportMrzOcr">ICAO 9303 Passport MRZ OCR</option>`;
    document.getElementById('countryCode').value = 'USA';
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

function fillAadhaarSample() {
  document.getElementById('idType').value = 'AadhaarUid';
  onIdTypeChange();
  document.getElementById('idInput').value = genValidVerhoeffAadhaar();
  document.getElementById('fullName').value = 'Aarav Sharma';
  document.getElementById('countryCode').value = 'IND';
}

function fillPassportSample() {
  document.getElementById('idType').value = 'NriPassport';
  onIdTypeChange();
  document.getElementById('verifyMethod').value = 'PassportMrzOcr';
  document.getElementById('idInput').value =
    'P<USADOE<<JOHN<<<<<<<<<<<<<<<<<<<<<<<<<<<<<<\nL898902C36USA6908061M9406236ZE184226B<<<<<14';
  document.getElementById('fullName').value = 'John Doe';
  document.getElementById('countryCode').value = 'USA';
}

async function runLiveIdVerification() {
  const stepper = document.getElementById('idVerifyStepper');
  stepper.innerHTML = `<div class="step-item">Running document verification checks...</div>`;
  const methodMap = { AadhaarOfflineXml: 0, AadhaarSandboxOtp: 1, PassportMrzOcr: 2, PassportSandbox: 3 };
  const res = await fetch('/api/public/verify-id-preview', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      identityType: document.getElementById('idType').value === 'AadhaarUid' ? 0 : 1,
      verificationMethod: methodMap[document.getElementById('verifyMethod').value],
      identifierOrPayload: document.getElementById('idInput').value,
      fullName: document.getElementById('fullName').value,
      metadata: document.getElementById('countryCode').value
    })
  });
  const data = await res.json();
  if (!res.ok || !data.isValid) {
    stepper.innerHTML = `<div class="step-item failed"><strong>Verification Failed:</strong>&nbsp;${data.error}</div>`;
    return;
  }

  stepper.innerHTML = (data.steps || []).map(s => `
    <div class="step-item passed">
      <span class="pill ok">${s.status}</span>
      <div><strong>${s.stepName}</strong><br><span style="color:var(--muted);">${s.laymanDetail}</span></div>
    </div>
  `).join('');
}

async function sendOtp(channel) {
  const dest = channel === 'Mobile' ? document.getElementById('phone').value.trim() : document.getElementById('email').value.trim();
  const res = await fetch('/api/public/send-otp', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ channel, destination: dest })
  });
  const data = await res.json();
  if (!res.ok) {
    document.getElementById('otpSandboxBanner').innerHTML = `<div class="alert err">${data.error}</div>`;
    return;
  }

  if (channel === 'Mobile') {
    mobileOtpToken = data.otpToken;
    mobileVerified = false;
    document.getElementById('mobileOtpBox').style.display = 'flex';
    document.getElementById('mobileOtpCode').value = data.sandboxOtpPreview;
    document.getElementById('mobileOtpStatus').textContent = 'OTP Sent';
    document.getElementById('mobileOtpStatus').className = 'pill warn';
  } else {
    emailOtpToken = data.otpToken;
    emailVerified = false;
    document.getElementById('emailOtpBox').style.display = 'flex';
    document.getElementById('emailOtpCode').value = data.sandboxOtpPreview;
    document.getElementById('emailOtpStatus').textContent = 'OTP Sent';
    document.getElementById('emailOtpStatus').className = 'pill warn';
  }

  document.getElementById('otpSandboxBanner').innerHTML =
    `<div class="alert info"><strong>POC Sandbox OTP (${channel}):</strong> Code <span class="mono">${data.sandboxOtpPreview}</span> pre-filled for quick testing. Click Verify ${channel} OTP.</div>`;
}

async function verifyOtp(channel) {
  const dest = channel === 'Mobile' ? document.getElementById('phone').value.trim() : document.getElementById('email').value.trim();
  const token = channel === 'Mobile' ? mobileOtpToken : emailOtpToken;
  const code = channel === 'Mobile' ? document.getElementById('mobileOtpCode').value : document.getElementById('emailOtpCode').value;

  const res = await fetch('/api/public/verify-otp', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ otpToken: token, code, destination: dest })
  });
  const data = await res.json();
  if (!res.ok || !data.verified) {
    document.getElementById('otpSandboxBanner').innerHTML = `<div class="alert err">${data.error || 'OTP invalid'}</div>`;
    return;
  }

  if (channel === 'Mobile') {
    mobileVerified = true;
    document.getElementById('mobileOtpStatus').textContent = 'Mobile Verified';
    document.getElementById('mobileOtpStatus').className = 'pill ok';
  } else {
    emailVerified = true;
    document.getElementById('emailOtpStatus').textContent = 'Email Verified';
    document.getElementById('emailOtpStatus').className = 'pill ok';
  }
}

async function loadCaptcha() {
  const res = await fetch('/api/public/captcha');
  const data = await res.json();
  captchaChallengeId = data.challengeId;
  document.getElementById('captchaSvgWrap').innerHTML = data.svg;
  document.getElementById('captchaAnswer').value = '';
}

async function loadLaymanDpdpNotice() {
  const lang = document.getElementById('consentLang').value;
  const res = await fetch(`/api/dpdp/notice?lang=${lang}`);
  const n = await res.json();
  document.getElementById('noticeTitle').textContent = n.title;
  document.getElementById('noticeSummary').textContent = n.summary;
  document.getElementById('noticeHighlights').innerHTML = (n.laymanHighlights || []).map(h => `<li>${h}</li>`).join('');
}

async function loadSlots() {
  const date = document.getElementById('visitDate').value;
  const res = await fetch(`/api/slots?date=${encodeURIComponent(date)}`);
  const slots = await res.json();
  document.getElementById('slotSelect').innerHTML = slots.map(s =>
    `<option value="${s.slotId}">${s.windowLabel} • ${s.gateCode} (${s.remainingCapacity.toLocaleString()} left)</option>`
  ).join('');
}

async function submitPublicRegistration() {
  const fb = document.getElementById('regFeedback');
  fb.innerHTML = '';

  const methodMap = { AadhaarOfflineXml: 0, AadhaarSandboxOtp: 1, PassportMrzOcr: 2, PassportSandbox: 3 };
  const payload = {
    identityType: document.getElementById('idType').value === 'AadhaarUid' ? 0 : 1,
    verificationMethod: methodMap[document.getElementById('verifyMethod').value],
    identifierOrPayload: document.getElementById('idInput').value,
    fullName: document.getElementById('fullName').value,
    gender: document.getElementById('gender').value,
    phoneNumber: document.getElementById('phone').value,
    email: document.getElementById('email').value,
    emergencyContactName: document.getElementById('emergencyName').value,
    emergencyContactPhone: document.getElementById('emergencyPhone').value,
    bloodGroup: document.getElementById('bloodGroup').value,
    medicalHistory: document.getElementById('medicalHistory').value.trim() || null,
    groupId: document.getElementById('groupId').value.trim() || null,
    groupName: document.getElementById('groupName').value.trim() || null,
    dateOfBirth: document.getElementById('dob').value || null,
    metadata: document.getElementById('countryCode').value,
    slotId: document.getElementById('slotSelect').value,
    consentAccepted: document.getElementById('consentAccepted').checked,
    language: document.getElementById('consentLang').value,
    grantedPurposes: ['EventSlotBookingAndQr', 'RfidWristbandIssuance', 'EmergencySafetyAndMissingPersonLocator'],
    isPublicSelfRegistration: true,
    captchaChallengeId,
    captchaAnswer: document.getElementById('captchaAnswer').value,
    mobileOtpToken,
    emailOtpToken
  };

  const res = await fetch('/api/register-and-book', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload)
  });
  const data = await res.json();
  loadCaptcha();

  if (!res.ok) {
    fb.innerHTML = `<div class="alert err">${data.error}</div>`;
    return;
  }

  fb.innerHTML = `<div class="alert ok">Registration &amp; Slot Booking Confirmed! Reference Token: <strong>${data.personTokenId}</strong></div>`;

  sessionStorage.setItem('secms_active_registration', JSON.stringify(data));
  renderSessionQrPass(data);
  goToStep(5);
}

function renderSessionQrPass(data) {
  const tab5 = document.getElementById('tabStep5');
  tab5.style.display = 'inline-flex';

  const stepsHtml = (data.verificationSteps || []).map(s =>
    `<div class="step-item passed"><span class="pill ok">${s.status}</span><div><strong>${s.stepName}</strong><br>${s.laymanDetail}</div></div>`
  ).join('');

  const visitDate = data.booking.visitDate || '';
  document.getElementById('qrPassOutput').innerHTML = `
    <div class="grid-2 qr-pass-grid">
      <div>
        <div class="qr-preview">
          ${data.qrSvg}
          <div style="text-align:center;">
            <div style="font-size:1.08rem;"><strong>${data.booking.bookingId}</strong></div>
            <div class="mono">${visitDate ? visitDate + ' • ' : ''}${data.booking.slotId} • Entry Gate: ${data.booking.gateCode}</div>
          </div>
        </div>
        <div class="row mt-12 no-print">
          <button type="button" class="secondary" onclick="linkAnotherFamilyMember('${data.groupId}', '${data.groupName}')">+ Register Another Family Member in ${data.groupId}</button>
          <button type="button" class="primary" onclick="window.print()">Print QR Pass</button>
        </div>
      </div>
      <div>
        <table>
          <tr><th>Booking &amp; Entry Gate</th><td class="mono"><strong>${data.booking.bookingId}</strong> • ${data.booking.gateCode} (${visitDate || data.booking.slotId})</td></tr>
          <tr><th>Visitor Name</th><td>${data.verifiedDisplayName} (${data.gender})</td></tr>
          <tr><th>Masked ID</th><td class="mono">${data.maskedIdentifier} (${data.visitorCategory})</td></tr>
          <tr><th>Emergency Contact</th><td>${data.emergencyContactName} — ${data.emergencyContactPhone}</td></tr>
          <tr><th>Blood Group &amp; Medical</th><td><span class="pill crit">${data.bloodGroup || 'Unknown'}</span> • ${data.medicalHistory || 'None reported'}</td></tr>
          <tr><th>Family / Group</th><td><strong>${data.groupId}</strong> (${data.groupName})</td></tr>
          <tr><th>DPDP Reference Token</th><td class="mono">${data.personTokenId}</td></tr>
        </table>
        <div class="print-hide-steps">
          <h3 class="mt-18">Completed Verification Steps</h3>
          <div class="stepper">${stepsHtml}</div>
        </div>
      </div>
    </div>
    <div class="print-only print-pass-footer">
      <strong>Entry Instructions:</strong> Present this printed or mobile QR pass along with your verified photo ID at <strong>${data.booking.gateCode}</strong> / RFID Counter to receive your waterproof reusable RFID wristband. Personal details are encrypted under DPDP Act 2023 and auto-erased 15 days after event completion.
    </div>
  `;
}

function restoreActiveSessionPass() {
  const raw = sessionStorage.getItem('secms_active_registration');
  if (!raw) return;
  try {
    const data = JSON.parse(raw);
    if (data && data.booking && data.qrSvg) {
      renderSessionQrPass(data);
    }
  } catch {
    sessionStorage.removeItem('secms_active_registration');
  }
}

function linkAnotherFamilyMember(gid, gname) {
  document.getElementById('groupId').value = gid;
  document.getElementById('groupName').value = gname;
  document.getElementById('idInput').value = '';
  document.getElementById('fullName').value = '';
  document.getElementById('idVerifyStepper').innerHTML = '';
  goToStep(1);
}

initDates();
loadLaymanDpdpNotice();
loadSlots();
loadCaptcha();
restoreActiveSessionPass();
