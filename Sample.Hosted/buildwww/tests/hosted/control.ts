import { createConnection } from 'node:net';
import { join } from 'node:path';
import type { PageSelector } from './pageCoverage';

export const suites = ['shell', 'identity', 'admin', 'profile'] as const;
export type Suite = (typeof suites)[number];
export type Account = { email: string; password: string; recoveryCode: string };
type Proof = 'confirm' | 'reset' | 'replacement' | 'totp';
type Operation = Proof | 'account' | 'compilation' | 'origins' | 'inventory' | 'stop';

export const managed = !!process.env.DRN_BROWSER_DIRECTORY;

// Only the test runner and the disposable integration process share this socket.
async function request<T>(operation: Operation, suite: Suite = 'shell', slot = '', value = ''): Promise<T> {
    const root = process.env.DRN_BROWSER_DIRECTORY;
    if (!root) throw new Error('Disposable host not configured');
    const socket = createConnection(join(root, 'host.sock'));
    socket.setEncoding('utf8');
    socket.setTimeout(45_000, () => socket.destroy());
    try {
        socket.write(JSON.stringify({ operation, suite, slot, value }) + '\n');
        let data = '';
        for await (const chunk of socket) {
            data += String(chunk);
            if (data.length > 1_000_000) break;
            if (!data.includes('\n')) continue;
            const response = JSON.parse(data) as { result?: T };
            if (response.result != null) return response.result;
            break;
        }
    } catch {
        // Transport exceptions and JSON parser excerpts may contain a credential.
    } finally {
        socket.destroy();
    }
    throw new Error(`Disposable host operation failed: ${operation}`);
}

export const account = (suite: Suite, slot: string) => request<Account>('account', suite, slot);
export const proof = (operation: Proof, suite: Suite, slot: string, value = '') =>
    request<string>(operation, suite, slot, value);
export const compilation = () => request<string>('compilation');
export const inventory = () => request<PageSelector[]>('inventory');
export const origins = () => request<Record<Suite, string>>('origins');
export const stopHost = () => request<boolean>('stop');

export function origin(suite: Suite) {
    if (!managed) return process.env.SAMPLE_HOSTED_URL ?? 'http://localhost:5998/';
    const url = process.env[`DRN_URL_${suite}`];
    if (!url || !/^http:\/\/127\.0\.0\.1:\d+\/$/.test(url)) throw new Error('Expected a private browser origin');
    return url;
}
