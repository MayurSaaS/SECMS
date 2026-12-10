function fillCreds(id, pass) {
  document.getElementById('loginId').value = id;
  document.getElementById('password').value = pass;
}

async function submitLogin(e) {
  e.preventDefault();
  const fb = document.getElementById('loginFeedback');
  fb.innerHTML = '';

  const loginId = document.getElementById('loginId').value.trim();
  const password = document.getElementById('password').value;

  const res = await fetch('/api/auth/login', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ loginId, password })
  });

  const data = await res.json();
  if (!res.ok || !data.authenticated) {
    fb.innerHTML = `<div class="alert err">${data.error || 'Invalid Login ID or Password.'}</div>`;
    return;
  }

  window.location.replace('/staff.html');
}
