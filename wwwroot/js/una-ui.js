// UNA UI interop: shared modal focus/scroll lock/Escape handling and browser file fallback.

const modalStack = [];

function onKeyDown(e) {
    if (e.key !== 'Escape' || modalStack.length === 0) return;
    const top = modalStack[modalStack.length - 1];
    if (top && top.closeOnEscape && top.dotNetRef) {
        e.preventDefault();
        top.dotNetRef.invokeMethodAsync('HandleEscape');
    }
}

export function openModal(modalId, dotNetRef, closeOnEscape) {
    const previouslyFocused = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    if (modalStack.length === 0) {
        document.body.style.overflow = 'hidden';
        document.addEventListener('keydown', onKeyDown);
    }
    modalStack.push({ id: modalId, dotNetRef, closeOnEscape, previouslyFocused });

    requestAnimationFrame(() => {
        const el = document.getElementById(modalId);
        if (!el) return;
        const focusable = el.querySelector('button, [href], input, select, textarea, [tabindex]:not([tabindex="-1"])');
        if (focusable instanceof HTMLElement) {
            focusable.focus();
        } else {
            el.focus();
        }
    });
}

export function closeModal(modalId) {
    const idx = modalStack.findIndex(m => m.id === modalId);
    let entry = null;
    if (idx >= 0) {
        entry = modalStack.splice(idx, 1)[0];
    }
    if (modalStack.length === 0) {
        document.body.style.overflow = '';
        document.removeEventListener('keydown', onKeyDown);
    }
    if (entry && entry.previouslyFocused && document.contains(entry.previouslyFocused)) {
        entry.previouslyFocused.focus();
    }
}

export function downloadBase64(fileName, contentType, base64) {
    const bin = atob(base64);
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    const blob = new Blob([bytes], { type: contentType });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = fileName;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
