import { spawn } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { createRequire } from 'node:module';
import { createServer } from 'node:net';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const clientRoot = fileURLToPath(new URL('..', import.meta.url));
const composeFile = fileURLToPath(new URL('../../../verification/compose.yml', import.meta.url));
const playwright = fileURLToPath(new URL('../node_modules/@playwright/test/cli.js', import.meta.url));
const args = process.argv.slice(2);
const discoveryOnly = args.includes('--list');
// Every invocation owns its containers and volumes; cleanup cannot touch a
// developer's running verification stack or an earlier synthetic checkpoint.
const mode = process.env.LINGUA_VERIFY_MODE || 'legacy-owner';
if (!['legacy-owner', 'shared-local', 'online'].includes(mode)) throw new Error('Unsupported LINGUA_VERIFY_MODE.');
const shared = mode === 'shared-local';
const online = mode === 'online';
const overlay = fileURLToPath(new URL(`../../../verification/compose.${shared ? 'profiles' : 'online'}.yml`, import.meta.url));
const project = `linguaread-app-smoke-${randomBytes(6).toString('hex')}`;
const compose = ['compose', '-f', composeFile, ...(shared || online ? ['-f', overlay] : []), '-p', project];
let child;
let interrupted = false;

for (const signal of ['SIGINT', 'SIGTERM']) {
  process.on(signal, () => {
    interrupted = true;
    child?.kill('SIGTERM');
  });
}

function run(command, commandArgs, env, timeout, { capture = false, input } = {}) {
  return new Promise((resolve, reject) => {
    let result = '';
    child = spawn(command, commandArgs, { cwd: clientRoot, env, timeout,
      stdio: [input ? 'pipe' : 'inherit', capture ? 'pipe' : 'inherit', 'inherit'] });
    if (capture) child.stdout.on('data', chunk => { result += chunk; });
    if (input) child.stdin.end(input);
    child.on('error', reject);
    child.on('close', (code, signal) => {
      child = undefined;
      if (code === 0) resolve(result);
      else reject(new Error(`${command} exited with ${signal || code}`));
    });
  });
}

async function freePort() {
  const server = createServer();
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  const port = server.address().port;
  await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()));
  return port;
}

const port = discoveryOnly ? 18082 : await freePort();
const env = {
  ...process.env,
  VERIFY_PORT: String(port),
  VERIFY_PLAYWRIGHT_VERSION: createRequire(import.meta.url)('@playwright/test/package.json').version,
  LINGUA_APP_SMOKE_URL: online ? 'https://web:8443' : `http://${shared ? 'localhost' : '127.0.0.1'}:${port}`,
};

async function runOnline() {
  // Everything, including browser trust and STARTTLS delivery, stays on the
  // internal network. Never pass a proof as an argument or print host stdout.
  await run('docker', [...compose, '--profile', 'test', 'build', 'browser'], env, 600_000);
  const host = (...command) => run('docker', [...compose, 'exec', '-T', 'api',
    'dotnet', 'LinguaReadApi.dll', 'host', ...command], env, 30_000, { capture: true });
  const id = (await host('status')).match(/Installation ([a-f0-9-]{36}) \(online\)/)?.[1];
  if (!id) throw new Error('The isolated installation did not reach online mode.');
  const link = (await host('bootstrap', id)).match(/^https:\/\/web:8443\/#account=bootstrap&token=[\w-]+$/m)?.[0];
  if (!link) throw new Error('No synthetic bootstrap link returned.');
  await run('docker', [...compose, 'run', '--rm', '--no-deps', '-T', 'browser', ...args], env, 360_000, { input: link + '\n' });
}

async function checkPublishedPorts() {
  const rows = await run('docker', [...compose, 'ps', '--format', 'json'], env, 30_000, { capture: true });
  const services = rows.trim().split(/\r?\n/).map(line => JSON.parse(line));
  const published = services.flatMap(service => (service.Publishers || [])
    .filter(binding => binding.PublishedPort)
    .map(binding => [service.Service, binding.URL, binding.PublishedPort, binding.TargetPort, binding.Protocol]));
  const expected = online ? [] : [['web', '127.0.0.1', port, 8080, 'tcp']];
  if (JSON.stringify(published) !== JSON.stringify(expected)) throw new Error('Unexpected published ports on the isolated stack.');
}

async function waitForApp() {
  // Compose's --wait also accepts merely "running" services without a health
  // check. Wait for migrations and auth bootstrap behind nginx, not just PID 1.
  for (let attempt = 0; attempt < 60; attempt++) {
    if (interrupted) throw new Error('App smoke interrupted');
    try {
      const ready = await fetch(`${env.LINGUA_APP_SMOKE_URL}/api/Health/ready`, { signal: AbortSignal.timeout(2_000) });
      if (!ready.ok) throw new Error('Database starting');
      const response = await fetch(`${env.LINGUA_APP_SMOKE_URL}/api/auth/status`, {
        headers: { 'X-LinguaRead-Protocol': '1' }, signal: AbortSignal.timeout(2_000)
      });
      if (response.ok) {
        const status = await response.json();
        if (shared ? status.accountMode === 'shared-local' && !status.isAuthenticated : status.needsSetup === true) return;
      }
    } catch {
      // Connection refused / nginx 502 while the isolated API is starting.
    }
    await delay(500);
  }
  throw new Error('The fresh synthetic app did not become ready for account setup.');
}

try {
  if (!discoveryOnly) {
    await run('docker', [...compose, 'up', '--build', '--detach', '--wait', '--wait-timeout', '180'], env, 900_000);
    if (interrupted) throw new Error('App smoke interrupted');
    await checkPublishedPorts();
    if (!online) await waitForApp();
  }
  if (online && !discoveryOnly) await runOnline();
  else await run(process.execPath, [playwright, 'test', '--config=playwright.app.config.ts', ...args], env, 300_000);
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
  if (!discoveryOnly) {
    await run('docker', [...compose, 'logs', '--no-color', '--tail', '80', 'web', 'api', 'db'], env, 30_000).catch(() => {});
  }
} finally {
  if (!discoveryOnly) {
    await run('docker', [...compose, '--profile', 'test', 'down', '--volumes', '--remove-orphans', '--rmi', 'local'], env, 60_000).catch(error => {
      console.error(`Could not clean up synthetic stack ${project}: ${error.message}`);
      process.exitCode = 1;
    });
  }
}
