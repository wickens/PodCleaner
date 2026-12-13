document.querySelectorAll('.copy').forEach(button => button.addEventListener('click', async () => {
    const url = new URL(button.dataset.path, window.location.origin).href;
    try {
        await navigator.clipboard.writeText(url);
        button.textContent = 'Copied ✓';
        setTimeout(() => button.textContent = 'Copy feed URL', 2000);
    } catch {
        window.prompt('Copy your feed URL', url);
    }
}));

const chapterToggle = document.querySelector('#Input_ChapterEnabled');
const chapterOptions = document.querySelector('[data-chapter-options]');
if (chapterToggle && chapterOptions) {
    const updateChapterOptions = () => { chapterOptions.hidden = !chapterToggle.checked; };
    chapterToggle.addEventListener('change', updateChapterOptions);
    updateChapterOptions();
}

// Poll the signed-in status endpoint without reloading forms the user may be editing.
const showCards = [...document.querySelectorAll('[data-show-id]')];
let anyFormEdited = false;
document.querySelectorAll('form').forEach(form => form.addEventListener('input', () => { anyFormEdited = true; }));

function ageText(instant) {
    const seconds = Math.max(0, Math.floor((Date.now() - Date.parse(instant)) / 1000));
    if (!Number.isFinite(seconds)) return '';
    return seconds < 60 ? `${seconds}s` : `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
}

async function refreshProgress(card) {
    try {
        const response = await fetch(`/api/shows/${encodeURIComponent(card.dataset.showId)}/progress`, { cache: 'no-store' });
        if (!response.ok || response.redirected) return;
        const result = await response.json();
        const active = result.active;
        const running = !!active || result.queued;
        const status = card.querySelector('.run-status');
        const panel = card.querySelector('[data-progress-panel]');
        const button = card.querySelector('[data-process-button]');
        button.disabled = running;
        if (active) {
            status.textContent = active.stage;
            panel.hidden = false;
            const episode = card.querySelector('[data-progress-episode]');
            episode.textContent = active.episode
                ? `Episode ${active.episodeNumber} of ${active.episodeTotal}: ${active.episode}` : '';
            const bar = card.querySelector('[data-progress-bar]');
            const percent = typeof active.percent === 'number' ? Math.round(active.percent) : null;
            if (percent === null) bar.removeAttribute('value'); else bar.value = percent;
            const duration = ageText(active.startedAt);
            const lastUpdate = ageText(active.updatedAt);
            const remaining = active.stage === 'Removing matching chapters' && typeof active.encodingSecondsRemaining === 'number' &&
                Date.now() - Date.parse(active.updatedAt) < 15000
                ? ` · About ${Math.max(1, Math.ceil(active.encodingSecondsRemaining / 60))} min encoding remaining` : '';
            card.querySelector('[data-progress-detail]').textContent =
                `${percent === null ? '' : `${percent}% · `}Running ${duration}${remaining} · Last progress ${lastUpdate} ago`;
        } else if (result.queued) {
            status.textContent = 'Queued for processing…';
            panel.hidden = true;
        } else {
            panel.hidden = true;
            if (result.lastError) status.textContent = result.lastError;
            else if (result.lastSuccess) status.textContent = `Updated ${new Date(result.lastSuccess).toLocaleString()}`;
            else status.textContent = 'Waiting for first update';
        }
        if (card.dataset.wasProcessing === 'true' && !running) {
            if (!anyFormEdited) window.location.reload();
            else status.textContent += ' · Refresh the page to update the feed link';
        }
        card.dataset.wasProcessing = running ? 'true' : 'false';
    } catch {
        // Keep the last displayed status if the network briefly drops.
    }
}

if (showCards.length) {
    const poll = () => showCards.forEach(card => refreshProgress(card));
    poll();
    setInterval(poll, 2500);
}

// Keep one form so settings on both tabs are submitted together.
document.querySelectorAll('[data-tabs]').forEach(tabs => {
    const form = tabs.closest('form');
    const panels = [...form.querySelectorAll('[data-tab-panel]')];
    const buttons = [...tabs.querySelectorAll('[data-tab]')];
    const select = name => { panels.forEach(panel => panel.hidden = panel.dataset.tabPanel !== name); buttons.forEach(button => button.setAttribute('aria-selected', String(button.dataset.tab === name))); };
    tabs.hidden = false;
    buttons.forEach(button => button.addEventListener('click', () => select(button.dataset.tab)));
    form.addEventListener('invalid', event => { const panel = event.target.closest('[data-tab-panel]'); if (panel) select(panel.dataset.tabPanel); }, true);
    const error = form.querySelector('.input-validation-error');
    select(error?.closest('[data-tab-panel]')?.dataset.tabPanel || 'general');
});
