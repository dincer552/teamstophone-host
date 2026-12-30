'use strict';

const http = require('node:http');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { WebSocketServer, WebSocket } = require('ws');

const PORT = Number(process.env.PORT || 3000);
const HOST = process.env.HOST || '127.0.0.1';
const STATE_DIR = process.env.TTP_STATE_DIR || '/var/lib/teamtophone-relay';
const STATE_FILE = path.join(STATE_DIR, 'state.json');
const ENROLLMENT_TOKEN = process.env.TTP_ENROLLMENT_TOKEN || '';
const MAX_PAYLOAD = 2 * 1024 * 1024;
const MAX_DEVICES_PER_HOST = 4;
const MAX_PENDING_PER_HOST = 8;
const AUTH_TIMEOUT_MS = 15000;
const RATE_WINDOW_MS = 60000;
const RATE_LIMIT = 40;

function log(event, meta) {
  const safe = meta && typeof meta === 'object' ? meta : {};
  // Deliberately never log message envelopes, request bodies, credentials, tokens or pairing secrets.
  console.log(JSON.stringify({
    at: new Date().toISOString(),
    event: String(event).slice(0, 48),
    ...safe
  }));
}

if (ENROLLMENT_TOKEN.length < 32) {
  console.error('TTP_ENROLLMENT_TOKEN must be a random value with at least 32 characters.');
  process.exit(1);
}

fs.mkdirSync(STATE_DIR, { recursive: true, mode: 0o700 });
try { fs.chmodSync(STATE_DIR, 0o700); } catch (_) {}

function loadState() {
  if (!fs.existsSync(STATE_FILE)) return { enrollmentUsed: false, hosts: {} };
  const parsed = JSON.parse(fs.readFileSync(STATE_FILE, 'utf8'));
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed) ||
      typeof parsed.enrollmentUsed !== 'boolean' ||
      !parsed.hosts || typeof parsed.hosts !== 'object' || Array.isArray(parsed.hosts)) {
    throw new Error('Relay state file is invalid; refusing to reset enrollment state.');
  }
  return { enrollmentUsed: parsed.enrollmentUsed, hosts: parsed.hosts };
}

let state = loadState();

function saveState() {
  const temp = STATE_FILE + '.tmp';
  fs.writeFileSync(temp, JSON.stringify(state), { mode: 0o600 });
  fs.chmodSync(temp, 0o600);
  fs.renameSync(temp, STATE_FILE);
  try { fs.chmodSync(STATE_FILE, 0o600); } catch (_) {}
}

function safeEqual(a, b) {
  const aa = Buffer.from(String(a || ''), 'utf8');
  const bb = Buffer.from(String(b || ''), 'utf8');
  return aa.length === bb.length && crypto.timingSafeEqual(aa, bb);
}

function randomId(bytes) {
  return crypto.randomBytes(bytes).toString('base64url');
}

function credentialHash(secret, salt) {
  return crypto.scryptSync(secret, salt, 32).toString('hex');
}

function verifyCredential(secret, record) {
  if (!record || typeof record.salt !== 'string' || typeof record.hash !== 'string') return false;
  const actual = credentialHash(secret, Buffer.from(record.salt, 'hex'));
  return safeEqual(actual, record.hash);
}

function parseMessage(data, isBinary) {
  if (isBinary) throw new Error('binary_not_supported');
  const raw = Buffer.isBuffer(data) ? data.toString('utf8') : String(data);
  if (Buffer.byteLength(raw, 'utf8') > MAX_PAYLOAD) throw new Error('message_too_large');
  const value = JSON.parse(raw);
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('invalid_message');
  return { raw, value };
}

function sendJson(ws, value) {
  if (!ws || ws.readyState !== WebSocket.OPEN) return false;
  const text = typeof value === 'string' ? value : JSON.stringify(value);
  if (Buffer.byteLength(text, 'utf8') > MAX_PAYLOAD) return false;
  ws.send(text, { binary: false }, (err) => {
    if (err) log('socket_send_error');
  });
  return true;
}

const ipRates = new Map();
function clientIp(req) {
  // Only trust the reverse-proxy header when the direct peer is loopback.
  const peer = req.socket.remoteAddress || '';
  if (peer === '127.0.0.1' || peer === '::1' || peer === '::ffff:127.0.0.1') {
    const forwarded = String(req.headers['x-forwarded-for'] || '').split(',')[0].trim();
    if (forwarded && forwarded.length < 80) return forwarded;
  }
  return peer;
}
function allowRate(ip) {
  const now = Date.now();
  let item = ipRates.get(ip);
  if (!item || now - item.start > RATE_WINDOW_MS) {
    item = { start: now, count: 0 };
    ipRates.set(ip, item);
  }
  item.count += 1;
  if (ipRates.size > 5000) {
    for (const [key, value] of ipRates) {
      if (now - value.start > RATE_WINDOW_MS) ipRates.delete(key);
    }
  }
  return item.count <= RATE_LIMIT;
}

const hosts = new Map(); // hostId -> { ws, pairId }
const devices = new Map(); // hostId -> Map(deviceId -> ws)
const pending = new Map(); // connectionId -> { ws, hostId, pairId, deviceId, nonce, timer }

function getDeviceMap(hostId) {
  let map = devices.get(hostId);
  if (!map) {
    map = new Map();
    devices.set(hostId, map);
  }
  return map;
}

function closeQuietly(ws, code, reason) {
  try {
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) {
      ws.close(code || 1008, reason || 'closed');
    }
  } catch (_) {}
}

function sendError(ws, code) {
  sendJson(ws, { type: 'error', code: String(code).slice(0, 64) });
}

function clearPending(connectionId) {
  const item = pending.get(connectionId);
  if (!item) return null;
  clearTimeout(item.timer);
  pending.delete(connectionId);
  return item;
}

function clearHostDependents(hostId, reason) {
  const map = devices.get(hostId);
  if (map) {
    for (const deviceWs of map.values()) closeQuietly(deviceWs, 1012, reason);
    devices.delete(hostId);
  }
  for (const [id, item] of pending) {
    if (item.hostId === hostId) {
      clearTimeout(item.timer);
      pending.delete(id);
      sendError(item.ws, 'host_offline');
      closeQuietly(item.ws, 1012, reason);
    }
  }
}

function removeHost(hostId, ws) {
  const current = hosts.get(hostId);
  if (!current || current.ws !== ws) return;
  hosts.delete(hostId);
  clearHostDependents(hostId, 'host_offline');
  log('host.disconnected', { host: hostId.slice(0, 12) });
}

function removeDevice(ws) {
  if (!ws.deviceAuth) return;
  const item = ws.deviceAuth;
  const map = devices.get(item.hostId);
  if (map && map.get(item.deviceId) === ws) {
    map.delete(item.deviceId);
    if (map.size === 0) devices.delete(item.hostId);
  }
  const host = hosts.get(item.hostId);
  if (host && host.ws.readyState === WebSocket.OPEN) {
    sendJson(host.ws, {
      type: 'device.disconnect',
      hostId: item.hostId,
      pairId: item.pairId,
      deviceId: item.deviceId
    });
  }
  ws.deviceAuth = null;
  log('device.disconnected', {
    host: item.hostId.slice(0, 12),
    device: item.deviceId.slice(0, 12)
  });
}

function handleHostRegistration(ws, message) {
  const type = message.type;
  if (type === 'host.register') {
    if (state.enrollmentUsed) {
      sendJson(ws, { type: 'auth.failed', error: 'enrollment_already_used' });
      closeQuietly(ws, 1008, 'enrollment_used');
      return;
    }
    if (message.protocol !== 1 || !safeEqual(message.enrollmentToken, ENROLLMENT_TOKEN)) {
      sendJson(ws, { type: 'auth.failed', error: 'invalid_enrollment' });
      closeQuietly(ws, 1008, 'invalid_enrollment');
      return;
    }

    const hostId = crypto.randomUUID();
    const credential = randomId(32);
    const salt = crypto.randomBytes(16);
    state.hosts[hostId] = {
      salt: salt.toString('hex'),
      hash: credentialHash(credential, salt),
      createdAt: new Date().toISOString()
    };
    state.enrollmentUsed = true;
    saveState();

    ws.hostId = hostId;
    ws.hostAuth = true;
    hosts.set(hostId, { ws, pairId: '' });
    sendJson(ws, { type: 'host.registered', hostId, credential });
    log('host.registered', { host: hostId.slice(0, 12) });
    return;
  }

  if (type === 'host.resume') {
    if (message.protocol !== 1) {
      sendJson(ws, { type: 'auth.failed', error: 'unsupported_protocol' });
      closeQuietly(ws, 1008, 'unsupported_protocol');
      return;
    }
    const hostId = String(message.hostId || '');
    const credential = String(message.credential || '');
    const record = state.hosts[hostId];
    if (!record || !verifyCredential(credential, record)) {
      sendJson(ws, { type: 'auth.failed', error: 'invalid_host_credentials' });
      closeQuietly(ws, 1008, 'invalid_credentials');
      return;
    }

    const old = hosts.get(hostId);
    if (old && old.ws !== ws) {
      closeQuietly(old.ws, 4001, 'replaced_by_new_session');
      clearHostDependents(hostId, 'host_reconnected');
    }
    ws.hostId = hostId;
    ws.hostAuth = true;
    hosts.set(hostId, { ws, pairId: '' });
    sendJson(ws, { type: 'host.ready', hostId });
    log('host.resumed', { host: hostId.slice(0, 12) });
    return;
  }

  sendJson(ws, { type: 'auth.failed', error: 'registration_required' });
  closeQuietly(ws, 1008, 'registration_required');
}

function onHostMessage(ws, raw, message) {
  if (!ws.hostAuth) {
    handleHostRegistration(ws, message);
    return;
  }

  const hostId = ws.hostId;
  if (message.type === 'host.pairing.ready') {
    const pairId = String(message.pairId || '');
    if (message.protocol !== 1 || !/^[a-f0-9]{32}$/i.test(pairId)) {
      sendError(ws, 'invalid_pair_id');
      return;
    }
    const current = hosts.get(hostId);
    if (!current || current.ws !== ws) return;
    if (current.pairId && current.pairId !== pairId) {
      const map = devices.get(hostId);
      if (map) {
        for (const deviceWs of map.values()) closeQuietly(deviceWs, 4003, 'pairing_rotated');
        devices.delete(hostId);
      }
    }
    current.pairId = pairId;
    log('host.pairing.ready', { host: hostId.slice(0, 12) });
    return;
  }

  if (message.type === 'host.device.auth.result') {
    const connectionId = String(message.connectionId || '');
    const waiting = clearPending(connectionId);
    if (!waiting || waiting.hostId !== hostId) return;
    if (message.deviceId !== waiting.deviceId || message.nonce !== waiting.nonce) {
      sendError(waiting.ws, 'device_auth_correlation_failed');
      closeQuietly(waiting.ws, 1008, 'auth_correlation_failed');
      return;
    }

    const accepted = message.accepted === true && typeof message.proof === 'string' && message.proof.length > 0;
    sendJson(waiting.ws, {
      type: 'device.auth.result',
      protocol: 1,
      connectionId,
      hostId,
      pairId: waiting.pairId,
      deviceId: waiting.deviceId,
      accepted,
      nonce: waiting.nonce,
      proof: accepted ? message.proof : ''
    });

    if (accepted) {
      const map = getDeviceMap(hostId);
      const previous = map.get(waiting.deviceId);
      if (previous && previous !== waiting.ws) closeQuietly(previous, 4001, 'replaced_by_new_session');
      waiting.ws.deviceAuth = {
        hostId,
        pairId: waiting.pairId,
        deviceId: waiting.deviceId
      };
      map.set(waiting.deviceId, waiting.ws);
      log('device.authenticated', {
        host: hostId.slice(0, 12),
        device: waiting.deviceId.slice(0, 12)
      });
    } else {
      closeQuietly(waiting.ws, 1008, 'device_rejected');
    }
    return;
  }

  if (message.type === 'host.data') {
    const pairId = String(message.pairId || '');
    const deviceId = String(message.deviceId || '');
    const envelope = message.envelope;
    const current = hosts.get(hostId);
    if (!current || current.ws !== ws || !current.pairId || pairId !== current.pairId ||
        !deviceId || !envelope || envelope.v !== 1 ||
        envelope.pairId !== pairId || envelope.deviceId !== deviceId) {
      return;
    }
    const map = devices.get(hostId);
    const deviceWs = map && map.get(deviceId);
    if (deviceWs && deviceWs.readyState === WebSocket.OPEN) sendJson(deviceWs, raw);
    return;
  }

  if (message.type === 'pong') return;
  sendError(ws, 'unsupported_host_message');
}

function onDeviceMessage(ws, raw, message) {
  if (!ws.deviceAuth) {
    if (message.type !== 'device.connect') {
      sendJson(ws, { type: 'device.rejected', reason: 'pairing_required' });
      closeQuietly(ws, 1008, 'pairing_required');
      return;
    }

    const hostId = String(message.hostId || '');
    const pairId = String(message.pairId || '');
    const deviceId = String(message.deviceId || '');
    const nonce = String(message.nonce || '');
    const proof = String(message.proof || '');
    const current = hosts.get(hostId);

    if (!current || current.ws.readyState !== WebSocket.OPEN || current.pairId !== pairId ||
        !/^[a-f0-9]{32}$/i.test(pairId) || !/^[A-Za-z0-9_-]{12,100}$/.test(deviceId) ||
        !/^[A-Za-z0-9_-]{22,100}$/.test(nonce) || !/^[A-Za-z0-9_-]{32,100}$/.test(proof)) {
      sendJson(ws, { type: 'device.rejected', reason: 'host_or_invite_unavailable' });
      closeQuietly(ws, 1008, 'invite_unavailable');
      return;
    }

    const map = devices.get(hostId);
    if (map && map.size >= MAX_DEVICES_PER_HOST && !map.has(deviceId)) {
      sendJson(ws, { type: 'device.rejected', reason: 'device_limit' });
      closeQuietly(ws, 1008, 'device_limit');
      return;
    }
    let pendingCount = 0;
    for (const item of pending.values()) if (item.hostId === hostId) pendingCount++;
    if (pendingCount >= MAX_PENDING_PER_HOST) {
      sendJson(ws, { type: 'device.rejected', reason: 'too_many_pending' });
      closeQuietly(ws, 1013, 'too_many_pending');
      return;
    }

    const connectionId = randomId(18);
    const timer = setTimeout(() => {
      const item = clearPending(connectionId);
      if (item) {
        sendError(item.ws, 'host_auth_timeout');
        closeQuietly(item.ws, 1008, 'auth_timeout');
      }
    }, AUTH_TIMEOUT_MS);

    pending.set(connectionId, {
      ws, hostId, pairId, deviceId, nonce, timer
    });

    sendJson(current.ws, {
      type: 'device.connect',
      connectionId,
      hostId,
      pairId,
      deviceId,
      nonce,
      proof
    });
    return;
  }

  const auth = ws.deviceAuth;
  if (message.type !== 'device.request') {
    if (message.type === 'ping') {
      sendJson(ws, { type: 'pong', time: Math.floor(Date.now() / 1000) });
      return;
    }
    sendError(ws, 'unsupported_device_message');
    return;
  }

  if (message.hostId !== auth.hostId || message.pairId !== auth.pairId ||
      message.deviceId !== auth.deviceId || !message.envelope ||
      message.envelope.v !== 1 || message.envelope.pairId !== auth.pairId ||
      message.envelope.deviceId !== auth.deviceId) {
    sendError(ws, 'invalid_device_envelope');
    return;
  }

  const host = hosts.get(auth.hostId);
  if (!host || host.ws.readyState !== WebSocket.OPEN || host.pairId !== auth.pairId) {
    sendError(ws, 'host_offline');
    return;
  }
  sendJson(host.ws, raw);
}

function handleSocket(ws, role, req) {
  ws.role = role;
  ws.ip = clientIp(req);
  ws.isAlive = true;
  log('socket.open', { role, ip: ws.ip.slice(0, 64) });

  ws.on('pong', () => { ws.isAlive = true; });
  ws.messageRate = { start: Date.now(), count: 0 };
  ws.on('message', (data, isBinary) => {
    const now = Date.now();
    if (now - ws.messageRate.start > RATE_WINDOW_MS) {
      ws.messageRate = { start: now, count: 0 };
    }
    ws.messageRate.count += 1;
    if (ws.messageRate.count > 300) {
      sendError(ws, 'message_rate_limited');
      closeQuietly(ws, 1013, 'message_rate_limited');
      return;
    }
    try {
      const parsed = parseMessage(data, isBinary);
      if (role === 'host') onHostMessage(ws, parsed.raw, parsed.value);
      else onDeviceMessage(ws, parsed.raw, parsed.value);
    } catch (err) {
      sendError(ws, err && err.message === 'message_too_large' ? 'message_too_large' : 'invalid_message');
      log('socket.invalid_message', { role });
      closeQuietly(ws, 1008, 'invalid_message');
    }
  });

  ws.on('close', () => {
    if (role === 'host' && ws.hostId) removeHost(ws.hostId, ws);
    if (role === 'device') {
      for (const [id, item] of pending) {
        if (item.ws === ws) {
          clearTimeout(item.timer);
          pending.delete(id);
        }
      }
      removeDevice(ws);
    }
    log('socket.closed', { role, ip: ws.ip.slice(0, 64) });
  });

  ws.on('error', () => log('socket.error', { role, ip: ws.ip.slice(0, 64) }));
}

const server = http.createServer((req, res) => {
  if (req.method === 'GET' && (req.url === '/health' || req.url === '/')) {
    const body = JSON.stringify({
      ok: true,
      app: 'TeamToPhone Relay',
      protocol: 1,
      liveHosts: hosts.size,
      liveDevices: Array.from(devices.values()).reduce((sum, map) => sum + map.size, 0)
    });
    res.writeHead(200, {
      'content-type': 'application/json; charset=utf-8',
      'cache-control': 'no-store',
      'content-length': Buffer.byteLength(body)
    });
    res.end(body);
    return;
  }
  res.writeHead(404, { 'content-type': 'text/plain', 'cache-control': 'no-store' });
  res.end('not found');
});

const wss = new WebSocketServer({
  noServer: true,
  maxPayload: MAX_PAYLOAD,
  perMessageDeflate: false,
  clientTracking: true
});

server.on('upgrade', (req, socket, head) => {
  const url = new URL(req.url, 'http://localhost');
  const role = url.pathname === '/v1/host' ? 'host' :
    url.pathname === '/v1/device' ? 'device' : '';
  if (!role) {
    socket.write('HTTP/1.1 404 Not Found\r\nConnection: close\r\n\r\n');
    socket.destroy();
    return;
  }

  const ip = clientIp(req);
  if (!allowRate(ip)) {
    socket.write('HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n');
    socket.destroy();
    return;
  }

  wss.handleUpgrade(req, socket, head, (ws) => {
    handleSocket(ws, role, req);
  });
});

const heartbeat = setInterval(() => {
  for (const ws of wss.clients) {
    if (ws.isAlive === false) {
      closeQuietly(ws, 4000, 'heartbeat_timeout');
      continue;
    }
    ws.isAlive = false;
    try { ws.ping(); } catch (_) {}
  }
}, 30000);
heartbeat.unref();

server.listen(PORT, HOST, () => {
  log('relay.started', { host: HOST, port: PORT, protocol: 1 });
});

function shutdown() {
  clearInterval(heartbeat);
  for (const ws of wss.clients) closeQuietly(ws, 1001, 'server_shutdown');
  server.close(() => process.exit(0));
  setTimeout(() => process.exit(1), 5000).unref();
}
process.on('SIGTERM', shutdown);
process.on('SIGINT', shutdown);
