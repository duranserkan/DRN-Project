/**
 * Global client-side error handler.
 *
 * Captures unhandled errors and promise rejections, then reports them
 * to the server via navigator.sendBeacon (non-blocking) or fetch fallback.
 * Adds safe notification history entries with the same client error reference.
 *
 * Rate-limited: max 5 errors per 60 seconds.
 * Deduplication: same message+source within 10 seconds suppressed.
 */

import drnApp from './drnApp.ts';
import drnDiagnostics from './drnDiagnostics.ts';

const MAX_ERRORS_PER_WINDOW = 5;
const RATE_WINDOW_MS = 60000;
const DEDUP_WINDOW_MS = 10000;
const REPORT_ENDPOINT = '~/Api/Diagnostics/ClientError/Report';
const DEFAULT_MAX_REPORT_BYTES = 3600;

type Report = ReturnType<typeof buildPayload>;
type ActionContext = Partial<Parameters<IDRN['ErrorHandler']['reportActionError']>[1]>;

function serializeReport(payload: Report, maxReportBytes: number) {
    const encoder = new TextEncoder();
    const report = { ...payload };
    let json = JSON.stringify(report);
    // Preserve the correlation ID and trim less useful diagnostics first.
    for (const field of ['stack', 'userAgent', 'url', 'source', 'message'] as const) {
        if (encoder.encode(json).byteLength <= maxReportBytes) return json;
        report.diagnosticLimited = true;
        const characters = Array.from(report[field]);
        let low = field === 'message' ? 1 : 0;
        let high = characters.length;
        while (low < high) {
            const middle = Math.ceil((low + high) / 2);
            report[field] = characters.slice(0, middle).join('');
            if (encoder.encode(JSON.stringify(report)).byteLength <= maxReportBytes) low = middle;
            else high = middle - 1;
        }
        const shortened = characters.slice(0, low).join('');
        report[field] = field === 'message' ? actionMessageOrFallback(shortened) : shortened;
        json = JSON.stringify(report);
    }
    return encoder.encode(json).byteLength <= maxReportBytes ? json : null;
}

let errorCount = 0;
let windowStart = Date.now();
const recentErrors = new Map<string, number>();
let handlingUnhandledError = false;

function createClientErrorId() {
    const bytes = globalThis.crypto.getRandomValues(new Uint8Array(16));
    return Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
}

/** Reserves a report slot if rate limiting and deduplication allow it. */
function tryReserveReportSlot(key: string) {
    const now = Date.now();

    // Reset rate window
    if (now - windowStart > RATE_WINDOW_MS) {
        errorCount = 0;
        windowStart = now;
    }

    // Rate limit
    if (errorCount >= MAX_ERRORS_PER_WINDOW) return false;

    // Dedup
    const lastSeen = recentErrors.get(key);
    if (lastSeen && now - lastSeen < DEDUP_WINDOW_MS) return false;

    recentErrors.set(key, now);
    errorCount++;

    // Prune old dedup entries
    if (recentErrors.size > 50) {
        for (const [k, v] of recentErrors) {
            if (now - v > DEDUP_WINDOW_MS) recentErrors.delete(k);
        }
    }

    return true;
}

function sendReport(payload: Report) {
    try {
        dispatchReport(payload);
    } catch {
        /* Reporting must not interrupt the failed action's feedback. */
    }
}

function dispatchReport(payload: Report) {
    const context = document.querySelector<HTMLElement>('[data-notification-context]')?.dataset;
    if (
        !context?.notificationOwner ||
        context.notificationOwner === 'anonymous' ||
        window.DRN?.Notifications?.isActive?.() === false
    )
        return;
    const configuredLimit = Number(context.clientErrorMaxRequestBodyBytes);
    const maxReportBytes =
        Number.isSafeInteger(configuredLimit) && configuredLimit > 0 ? configuredLimit : DEFAULT_MAX_REPORT_BYTES;
    const json = serializeReport(payload, maxReportBytes);
    if (json === null) return;
    const endpoint = drnApp.url(REPORT_ENDPOINT);

    // Prefer sendBeacon for non-blocking fire-and-forget
    if (typeof navigator.sendBeacon === 'function') {
        const blob = new Blob([json], { type: 'application/json' });
        const sent = navigator.sendBeacon(endpoint, blob);
        if (sent) return;
    }

    // Fetch fallback
    fetch(endpoint, {
        method: 'POST',
        headers: {
            'Content-Type': 'application/json',
        },
        body: json,
        keepalive: true,
    }).catch(function () {
        /* silently ignore reporting failures */
    });
}

/** Explicit action boundary. Global errors cannot reliably identify user intent. */
function reportActionError(error: unknown, context: ActionContext = {}) {
    try {
        return reportActionErrorCore(error, context);
    } catch {
        // Feedback must not replace the original action failure.
        return null;
    }
}

function errorMessage(error: unknown, fallback: string): string {
    const value = error instanceof Error ? error.message : error;
    switch (typeof value) {
        case 'string':
            return value;
        case 'number':
        case 'boolean':
        case 'bigint':
        case 'symbol':
            return String(value);
        case 'object':
        case 'function':
        case 'undefined':
            return fallback;
    }
}

function actionMessageOrFallback(message: string): string {
    return /\P{White_Space}/u.test(message) ? message : 'Action failed';
}

function reportActionErrorCore(error: unknown, context: ActionContext) {
    const notifications = window.DRN?.Notifications;
    if (typeof context.operation !== 'string' || !context.operation.trim() || notifications?.isActive?.() !== true)
        return null;

    const message = errorMessage(error, 'Action failed');
    const stack = error instanceof Error ? error.stack : '';
    const payload = buildPayload(message, 'user-action', 0, 0, stack);
    payload.message = actionMessageOrFallback(payload.message);
    // Each action occurrence needs its own reference. Keep the shared rate limit.
    if (tryReserveReportSlot(payload.clientErrorId)) sendReport(payload);

    const publicMessage =
        typeof context.message === 'string' && context.message.trim()
            ? context.message
            : 'The action could not be completed. Check the current state before trying again.';
    const record = notifications.publish({
        type: 'error',
        title: 'Action could not be completed',
        message: publicMessage,
        clientErrorId: payload.clientErrorId,
        clientErrorDetails: notificationDetails(
            message,
            'user-action',
            0,
            0,
            stack,
            payload.url,
            actionMessageOrFallback,
        ),
        operation: context.operation,
        persist: context.persist !== false,
    });
    if (record) window.DRN.Toast.show({ type: 'error', message: publicMessage, record: false });
    return record;
}

function isDuplicateErrorHeading(heading: string, message: string) {
    const errorHeading = /^[\w.$]+:(.*)$/.exec(heading);
    const displayedMessage = typeof message === 'string' ? message.replace(/^Uncaught(?: \(in promise\))?\s+/, '') : '';
    return (
        errorHeading !== null &&
        (heading === displayedMessage || errorHeading[1]!.replace(/^[ \t]+/, '') === displayedMessage)
    );
}

function isStackFrame(line: string) {
    if (/^at\s+\S/.test(line.trimStart())) return true;
    const separator = line.indexOf('@');
    // Firefox/Safari frames need a nonempty location between '@' and ':line'.
    return separator >= 0 && /:\d/.test(line.slice(separator + 2));
}

function notificationDetails(
    message: string,
    source: string,
    line: number,
    column: number,
    stack: unknown,
    safePageUrl: string,
    formatMessage?: (message: string) => string,
) {
    let clipped = false;
    function field(value: unknown, maximum: number) {
        const text = typeof value === 'string' ? value : '';
        if (text.length <= maximum) return text;
        clipped = true;
        const end = /[\uD800-\uDBFF]/.test(text.charAt(maximum - 1)) ? maximum - 1 : maximum;
        return text.slice(0, end);
    }
    const prefix = field(message, 500);
    const displayMessage = formatMessage ? formatMessage(prefix) : prefix;
    let stackText = field(stack, 2000);
    const firstLine = stackText.split('\n', 1)[0]!;
    const heading = firstLine.trimEnd();
    if (isDuplicateErrorHeading(heading, displayMessage)) stackText = stackText.slice(firstLine.length + 1);
    // Recognize browser frame lines without replacing or reconstructing the original stack.
    const hasFrames = stackText.split('\n').some(isStackFrame);
    const fields = [
        `Message: ${displayMessage}`,
        `Source: ${field(source, 200)}`,
        `Line: ${line}, column: ${column}`,
        `Page: ${field(safePageUrl, 500)}`,
    ];
    if (clipped) fields.push('Diagnostic details were truncated.');
    fields.push(`Stack:\n${[stackText, hasFrames ? '' : 'Stack frames unavailable'].filter(Boolean).join('\n')}`);
    return fields.filter(Boolean).join('\n');
}

function buildPayload(message: string, source: string, line: number, column: number, stack: string | undefined) {
    const capture = drnDiagnostics.createCapture();
    let clipped = false;
    function field(value: string | undefined, maximum: number, isUrl = false) {
        let safe;
        if (isUrl) safe = capture.url(value || '');
        else safe = capture.text(typeof value === 'string' ? value : '');
        if (safe.length <= maximum) return safe;
        clipped = true;
        const end = /[\uD800-\uDBFF]/.test(safe.charAt(maximum - 1)) ? maximum - 1 : maximum;
        return safe.slice(0, end);
    }
    const normalizedSource = source.trim().replaceAll('\\', '/');
    const hasSourceScheme = /^[a-z][a-z\d+.-]*:/i.test(normalizedSource);
    const sourceIsUrl = hasSourceScheme || /[/#?]/.test(normalizedSource);
    let sourceValue = source;
    if (sourceIsUrl) {
        sourceValue = normalizedSource;
        if (sourceValue.startsWith('//')) sourceValue = 'https:' + sourceValue;
        else if (!hasSourceScheme && !sourceValue.startsWith('/')) sourceValue = '/' + sourceValue;
    }
    const payload = {
        clientErrorId: createClientErrorId(),
        message: field(message, 500),
        source: field(sourceValue, 200, sourceIsUrl),
        line: line || 0,
        column: column || 0,
        stack: field(stack, 2000),
        url: field(window.location.href, 500, true),
        userAgent: field(navigator.userAgent, 300),
        timestamp: new Date().toISOString(),
        diagnosticRedacted: capture.status.redacted,
        diagnosticLimited: clipped || capture.status.limited,
    };
    return payload;
}

function reportUnhandledError(...[event, isRejection]: [ErrorEvent, false] | [PromiseRejectionEvent, true]) {
    if (handlingUnhandledError) return;
    handlingUnhandledError = true;
    try {
        const reason: unknown = isRejection ? event.reason : event.error;
        const message = isRejection ? errorMessage(reason || null, 'Unhandled Promise Rejection') : event.message || '';
        const source = isRejection ? 'unhandledrejection' : event.filename || '';
        const line = isRejection ? 0 : event.lineno || 0;
        const column = isRejection ? 0 : event.colno || 0;
        const stackValue =
            reason && (typeof reason === 'object' || typeof reason === 'function') && 'stack' in reason
                ? reason.stack
                : undefined;
        const stack = typeof stackValue === 'string' ? stackValue : '';
        const payload = buildPayload(message, source, line, column, stack);
        const key = (isRejection ? 'promise|' : '') + payload.message + '|' + payload.source + '|' + line;
        if (!tryReserveReportSlot(key)) return;
        sendReport(payload);

        const notifications = window.DRN?.Notifications;
        if (notifications?.isActive() !== true) return;
        const messageForUser =
            'A page encountered a problem. If you were completing an action, check its result before trying again.';
        const record = notifications.publish({
            type: 'error',
            title: 'An unexpected error occurred',
            message: messageForUser,
            clientErrorId: payload.clientErrorId,
            clientErrorDetails: notificationDetails(message, payload.source, line, column, stack, payload.url),
            operation: 'Page error',
        });
        if (record) window.DRN.Toast?.show({ type: 'error', message: messageForUser, record: false });
    } catch {
        /* A failing global handler must not generate another unhandled error. */
    } finally {
        handlingUnhandledError = false;
    }
}

/** Installs global handlers without suppressing the browser's default error reporting. */
function install() {
    window.addEventListener('error', (event) => reportUnhandledError(event, false));
    window.addEventListener('unhandledrejection', (event) => reportUnhandledError(event, true));
}

const drnErrorHandler = {
    install: install,
    reportActionError,
};

export default drnErrorHandler;
