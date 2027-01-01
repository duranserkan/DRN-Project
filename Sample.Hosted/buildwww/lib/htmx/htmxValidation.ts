// htmxValidation.ts
// Replaces jQuery + jQuery Validate + jQuery Validate Unobtrusive
// with aspnet-client-validation (~4 KB gzipped, zero dependencies).
//
// Custom providers must be registered BEFORE bootstrap() is called.
// See: https://andrewlock.net/adding-client-side-validation-to-aspnet-core-without-jquery-or-unobtrusive-validation/
//
// Usage — add a custom provider:
//   DRN.Validation.addProvider('endswith', (value, element, params) => {
//       if (!value) return true; // Let [Required] handle empty
//       return value.endsWith(params.value);
//   });

import { ValidationService, type ValidatableElement } from 'aspnet-client-validation';

// aspnet-client-validation 0.11.1 keeps these runtime indexes private in its declarations.
type ValidationIndexes = {
    options?: { root?: ParentNode };
    elementUIDs: { node: Node; uid: string }[];
    formInputs: Record<string, string[]>;
    formEvents: Record<string, { remove(): void }>;
    inputEvents: Record<string, { remove(): void }>;
    messageFor: Record<string, Record<string, Element[]>>;
    validators: Record<string, unknown>;
    summary: Record<string, unknown>;
    elementByUID: Record<string, unknown>;
};

function containsValidationMessage(root: ParentNode) {
    const selector = '[data-valmsg-for]';
    const isMessage =
        root instanceof Element &&
        (root instanceof HTMLElement ? Object.hasOwn(root.dataset, 'valmsgFor') : root.matches(selector));
    return isMessage || root.querySelector(selector) !== null;
}

// A detached field fragment has lost its containing form. Message spans have no UID of their own.
function removeMessages(root: ParentNode, messageFor: ValidationIndexes['messageFor']) {
    for (const fields of Object.values(messageFor)) {
        for (const [field, spans] of Object.entries(fields)) {
            for (let index = spans.length - 1; index >= 0; index--) {
                if (root.contains(spans[index]!)) spans.splice(index, 1);
            }
            if (!spans.length) delete fields[field];
        }
    }
}

function removeFormInputs(indexes: ValidationIndexes, removedUIDs: Set<string>) {
    // Remove detached input UIDs from forms that remain outside the swapped subtree.
    for (const [formUID, inputUIDs] of Object.entries(indexes.formInputs || {})) {
        const remainingInputUIDs = inputUIDs.filter((uid) => !removedUIDs.has(uid));
        if (remainingInputUIDs.length > 0) {
            indexes.formInputs[formUID] = remainingInputUIDs;
            continue;
        }

        indexes.formEvents?.[formUID]?.remove?.();
        delete indexes.formEvents?.[formUID];
        delete indexes.formInputs[formUID];
        delete indexes.messageFor?.[formUID];
        removedUIDs.add(formUID);
    }
}

class DrnValidationService extends ValidationService {
    // Keep Razor's boolean validation state in sync without replacing other ARIA values.
    override highlight(input: ValidatableElement, errorClass: string, validClass: string) {
        super.highlight(input, errorClass, validClass);
        if (input.ariaInvalid === 'false') input.ariaInvalid = 'true';
    }

    override unhighlight(input: ValidatableElement, errorClass: string, validClass: string) {
        super.unhighlight(input, errorClass, validClass);
        if (input.ariaInvalid !== 'true') return;

        // One control can have separate validation messages for related fields.
        const hasRemainingError = input
            .getAttribute('aria-describedby')
            ?.split(/\s+/)
            .some((id) =>
                input.ownerDocument.getElementById(id)?.classList.contains(this.ValidationMessageCssClassName),
            );
        if (!hasRemainingError) input.ariaInvalid = 'false';
    }

    // aspnet-client-validation 0.11.1 removes listeners but retains detached DOM nodes in its UID indexes.
    override remove(root?: ParentNode) {
        const indexes = this as unknown as ValidationIndexes;
        const removalRoot = root ?? indexes.options?.root ?? document.body;
        super.remove(removalRoot);

        if (containsValidationMessage(removalRoot)) removeMessages(removalRoot, indexes.messageFor);

        // removeInput can assign a UID even to an input that was never scanned.
        const elementUIDs = indexes.elementUIDs;
        if (!elementUIDs.length) return;
        const removedUIDs = new Set<string>();
        for (const entry of elementUIDs) {
            if (removalRoot.contains(entry.node)) removedUIDs.add(entry.uid);
        }
        if (removedUIDs.size === 0) return;

        removeFormInputs(indexes, removedUIDs);

        for (const uid of removedUIDs) {
            indexes.formEvents?.[uid]?.remove?.();
            indexes.inputEvents?.[uid]?.remove?.();
            delete indexes.formEvents?.[uid];
            delete indexes.formInputs?.[uid];
            delete indexes.messageFor?.[uid];
            delete indexes.inputEvents?.[uid];
            delete indexes.validators?.[uid];
            delete indexes.summary?.[uid];
            delete indexes.elementByUID?.[uid];
        }

        indexes.elementUIDs = elementUIDs.filter((entry) => !removedUIDs.has(entry.uid));
    }
}

const validationService = new DrnValidationService();

// Expose hook for custom validation providers
// Register providers BEFORE bootstrap() — call from appPostload.ts or page scripts
window.DRN = window.DRN || {};
window.DRN.Validation = validationService;

// Activate validation — scans the DOM for data-val-* attributes.
// ValidationService constructor captures document.body as root.
// When loaded in <head> (via htmx bundle), document.body is null.
// Defer bootstrap and pass root explicitly so it resolves correctly.
// watch: true enables MutationObserver to auto-scan new DOM nodes (htmx swaps).
if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', () => {
        validationService.bootstrap({ root: document.body, watch: true });
    });
} else {
    validationService.bootstrap({ watch: true });
}
