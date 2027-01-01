import { spawn } from 'node:child_process';
import { createConnection, createServer } from 'node:net';
import { createInterface } from 'node:readline';

// The pinned container has no network interface except its own loopback. Share only
// the browser transport socket. The account channel stays outside this mount.
const host = '127.0.0.1';
const args = ['node_modules/playwright/cli.js', 'run-server', '--host', host, '--port', '0'];
const server = spawn(process.execPath, args, {
    stdio: ['pipe', 'pipe', 'ignore'],
});
server.once('exit', () => process.exit(1));
const lines = createInterface({ input: server.stdout });
for await (const line of lines) {
    const ready = /^Listening on ws:\/\/127\.0\.0\.1:(\d+)\/$/.exec(line);
    if (!ready) continue;
    const port = Number(ready[1]);
    createServer((client) => {
        const upstream = createConnection({ host, port });
        client.on('error', () => upstream.destroy());
        upstream.on('error', () => client.destroy());
        client.on('close', () => upstream.destroy());
        upstream.on('close', () => client.destroy());
        client.pipe(upstream).pipe(client);
    }).listen('/transport/browser.sock');
    break;
}
