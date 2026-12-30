'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const net = require('node:net');
const http = require('node:http');
const { spawn } = require('node:child_process');
const WebSocket = require('ws');

function freePort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const port = server.address().port;
      server.close(() => resolve(port));
    });
  });
}

function waitOpen(ws) {
  return new Promise((resolve, reject) => {
    ws.once('open', resolve);
    ws.once('error', reject);
  });
}

function nextJson(ws, timeoutMs = 3000) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      ws.off('message', onMessage);
      reject(new Error('Timed out waiting for relay message'));
    }, timeoutMs);
    function onMessage(data) {
      clearTimeout(timer);
      ws.off('message', onMessage);
      try { resolve(JSON.parse(data.toString())); }
      catch (err) { reject(err); }
    }
    ws.on('message', onMessage);
  });
}

async function waitHealth(port, child) {
  const deadline = Date.now() + 8000;
  while (Date.now() < deadline) {
    if (child.exitCode !== null) throw new Error('Relay exited before health check');
    try {
      const body = await new Promise((resolve, reject) => {
        const req = http.get({ host: '127.0.0.1', port, path: '/health', timeout: 500 }, (res) => {
          let text = '';
          res.setEncoding('utf8');
          res.on('data', part => text += part);
          res.on('end', () => resolve(text));
        });
        req.on('error', reject);
        req.on('timeout', () => req.destroy(new Error('health timeout')));
      });
      if (JSON.parse(body).ok === true) return;
    } catch (_) {}
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  throw new Error('Relay health endpoint did not start');
}

test('relay enrolls one Host, routes encrypted envelopes, and stores no messages', async (t) => {
  const stateDir = fs.mkdtempSync(path.join(os.tmpdir(), 'ttp-relay-test-'));
  const port = await freePort();
  const enrollmentToken = 'test-enrollment-token-' + 'x'.repeat(40);
  const serverPath = path.resolve(__dirname, '..', 'server.js');
  const child = spawn(process.execPath, [serverPath], {
    env: {
      ...process.env,
      HOST: '127.0.0.1',
      PORT: String(port),
      TTP_STATE_DIR: stateDir,
      TTP_ENROLLMENT_TOKEN: enrollmentToken
    },
    stdio: ['ignore', 'ignore', 'pipe']
  });

  let host;
  let device;
  let resumedHost;
  t.after(async () => {
    if (device) device.terminate();
    if (host) host.terminate();
    if (resumedHost) resumedHost.terminate();
    if (child.exitCode === null) {
      child.kill('SIGTERM');
      await new Promise(resolve => {
        const timer = setTimeout(() => {
          if (child.exitCode === null) child.kill('SIGKILL');
          resolve();
        }, 2500);
        child.once('exit', () => { clearTimeout(timer); resolve(); });
      });
    }
    fs.rmSync(stateDir, { recursive: true, force: true });
  });

  await waitHealth(port, child);
  host = new WebSocket('ws://127.0.0.1:' + port + '/v1/host');
  await waitOpen(host);

  host.send(JSON.stringify({
    type: 'host.register',
    protocol: 1,
    enrollmentToken
  }));
  const registered = await nextJson(host);
  assert.equal(registered.type, 'host.registered');
  assert.ok(registered.hostId);
  assert.ok(registered.credential);

  const hostId = registered.hostId;
  const pairId = 'a'.repeat(32);
  host.send(JSON.stringify({
    type: 'host.pairing.ready',
    protocol: 1,
    hostId,
    pairId
  }));

  device = new WebSocket('ws://127.0.0.1:' + port + '/v1/device');
  await waitOpen(device);
  const deviceId = 'test-device-0001';
  const nonce = Buffer.alloc(16, 9).toString('base64url');
  device.send(JSON.stringify({
    type: 'device.connect',
    hostId,
    pairId,
    deviceId,
    nonce,
    proof: Buffer.alloc(32, 7).toString('base64url')
  }));

  const forwarded = await nextJson(host);
  assert.equal(forwarded.type, 'device.connect');
  assert.ok(forwarded.connectionId);

  host.send(JSON.stringify({
    type: 'host.device.auth.result',
    protocol: 1,
    connectionId: forwarded.connectionId,
    hostId,
    deviceId,
    accepted: true,
    nonce,
    proof: Buffer.alloc(32, 5).toString('base64url')
  }));

  const authenticated = await nextJson(device);
  assert.equal(authenticated.type, 'device.auth.result');
  assert.equal(authenticated.accepted, true);
  assert.equal(authenticated.proof, Buffer.alloc(32, 5).toString('base64url'));

  const sentinel = 'SYNTHETIC_TEST_MESSAGE_MUST_NOT_BE_STORED';
  const requestEnvelope = {
    v: 1, pairId, deviceId,
    iv: Buffer.alloc(16, 1).toString('base64url'),
    data: Buffer.from(sentinel).toString('base64url'),
    mac: Buffer.alloc(32, 2).toString('base64url')
  };
  device.send(JSON.stringify({
    type: 'device.request',
    hostId, pairId, deviceId,
    envelope: requestEnvelope
  }));

  const routedRequest = await nextJson(host);
  assert.equal(routedRequest.type, 'device.request');
  assert.equal(routedRequest.envelope.data, requestEnvelope.data);

  const responseEnvelope = {
    v: 1, pairId, deviceId,
    iv: Buffer.alloc(16, 3).toString('base64url'),
    data: Buffer.from('SYNTHETIC_RESPONSE').toString('base64url'),
    mac: Buffer.alloc(32, 4).toString('base64url')
  };
  host.send(JSON.stringify({
    type: 'host.data',
    hostId, pairId, deviceId,
    envelope: responseEnvelope
  }));

  const routedResponse = await nextJson(device);
  assert.equal(routedResponse.type, 'host.data');
  assert.equal(routedResponse.envelope.data, responseEnvelope.data);

  const persisted = fs.readFileSync(path.join(stateDir, 'state.json'), 'utf8');
  assert.equal(persisted.includes(sentinel), false);
  assert.equal(persisted.includes(enrollmentToken), false);
  const saved = JSON.parse(persisted);
  assert.equal(saved.enrollmentUsed, true);
  assert.ok(saved.hosts[hostId].hash);
  assert.equal(saved.hosts[hostId].hash, saved.hosts[hostId].hash.toLowerCase());
  assert.equal(persisted.includes(registered.credential), false);

  const secondHost = new WebSocket('ws://127.0.0.1:' + port + '/v1/host');
  await waitOpen(secondHost);
  secondHost.send(JSON.stringify({
    type: 'host.register',
    protocol: 1,
    enrollmentToken
  }));
  const rejected = await nextJson(secondHost);
  assert.equal(rejected.type, 'auth.failed');
  assert.equal(rejected.error, 'enrollment_already_used');
  secondHost.terminate();

  resumedHost = new WebSocket('ws://127.0.0.1:' + port + '/v1/host');
  await waitOpen(resumedHost);
  resumedHost.send(JSON.stringify({
    type: 'host.resume',
    protocol: 1,
    hostId,
    credential: registered.credential
  }));
  const resumed = await nextJson(resumedHost);
  assert.equal(resumed.type, 'host.ready');
  assert.equal(resumed.hostId, hostId);
  if (device.readyState !== WebSocket.CLOSED) {
    await new Promise(resolve => device.once('close', resolve));
  }
  assert.equal(device.readyState, WebSocket.CLOSED);
});
