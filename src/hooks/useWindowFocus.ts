import { useSyncExternalStore } from "react";

function subscribeToWindowFocus(onChange: () => void): () => void {
    window.addEventListener("focus", onChange);
    window.addEventListener("blur", onChange);

    return () => {
        window.removeEventListener("focus", onChange);
        window.removeEventListener("blur", onChange);
    };
}

function hasWindowFocus(): boolean {
    return document.hasFocus();
}

export function useWindowFocus(): boolean {
    return useSyncExternalStore(subscribeToWindowFocus, hasWindowFocus);
}
