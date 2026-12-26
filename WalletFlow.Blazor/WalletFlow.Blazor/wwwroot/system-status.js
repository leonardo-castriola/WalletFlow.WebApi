(() => {
    const DELAYS_MS = [1000, 2000, 3000, 5000];
    const MAX_DURATION_MS = 60000;

    let currentState = "waking";
    let polling = false;
    let pollTimer = null;
    let startedAt = 0;
    let attempt = 0;

    function getBadges() {
        return Array.from(document.querySelectorAll("[data-system-status-badge]"));
    }

    function applyState(state) {
        currentState = state;
        const text = state === "ready"
            ? "Sistema Pronto"
            : state === "timeout"
                ? "Serviços indisponíveis"
                : "Acordando serviços...";

        for (const badge of getBadges()) {
            badge.dataset.state = state;
            const textEl = badge.querySelector("[data-system-status-text]");
            if (textEl) textEl.textContent = text;
            const retryBtn = badge.querySelector("[data-system-status-retry]");
            if (retryBtn) retryBtn.hidden = state !== "timeout";
        }
    }

    async function checkOnce() {
        if (getBadges().length === 0) {
            polling = false;
            return;
        }

        try {
            const controller = new AbortController();
            const timeoutId = setTimeout(() => controller.abort(), 3500);
            let response;
            try {
                response = await fetch("/api/system-status", {
                    cache: "no-store",
                    headers: { Accept: "application/json" },
                    signal: controller.signal
                });
            } finally {
                clearTimeout(timeoutId);
            }

            if (response.ok) {
                const payload = await response.json().catch(() => null);
                if (payload && payload.ready === true) {
                    polling = false;
                    applyState("ready");
                    return;
                }
            }
        } catch {
            // Servicos ainda acordando ou inacessiveis temporariamente.
        }

        if (Date.now() - startedAt >= MAX_DURATION_MS) {
            polling = false;
            applyState("timeout");
            return;
        }

        const delay = DELAYS_MS[Math.min(attempt, DELAYS_MS.length - 1)];
        attempt++;
        pollTimer = setTimeout(checkOnce, delay);
    }

    function startPolling(force = false) {
        if (getBadges().length === 0) return;

        if (!force && currentState === "ready") {
            applyState("ready");
            return;
        }

        if (polling && !force) {
            applyState(currentState);
            return;
        }

        if (pollTimer) {
            clearTimeout(pollTimer);
            pollTimer = null;
        }

        polling = true;
        startedAt = Date.now();
        attempt = 0;
        applyState("waking");
        checkOnce();
    }

    document.addEventListener("click", event => {
        const target = event.target;
        if (target instanceof Element && target.matches("[data-system-status-retry]")) {
            startPolling(true);
        }
    });

    function syncBadges() {
        if (getBadges().length === 0) return;
        if (currentState === "ready") {
            applyState("ready");
        } else {
            startPolling(false);
        }
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", syncBadges);
    } else {
        syncBadges();
    }

    // Mantem badges sincronizados apos navegacao aprimorada (Enhanced Navigation / Blazor)
    const observer = new MutationObserver(() => {
        for (const badge of getBadges()) {
            if (badge.dataset.state !== currentState) {
                applyState(currentState);
            }
        }
        if (currentState !== "ready" && !polling && getBadges().length > 0 && currentState !== "timeout") {
            startPolling(false);
        }
    });

    const startObserving = () => {
        if (document.body) {
            observer.observe(document.body, { childList: true, subtree: true });
            syncBadges();
        }
    };

    if (document.body) {
        startObserving();
    } else {
        document.addEventListener("DOMContentLoaded", startObserving);
    }
})();
