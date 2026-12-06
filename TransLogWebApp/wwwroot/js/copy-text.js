// Part 7a2: "Copy" buttons. A button with data-copy="elementId" copies that element's text (a textarea's value).
(function () {
    document.addEventListener('click', async function (e) {
        const btn = e.target.closest('[data-copy]');
        if (!btn) return;
        const el = document.getElementById(btn.getAttribute('data-copy'));
        if (!el) return;
        const text = 'value' in el ? el.value : el.textContent;
        const label = btn.innerHTML;
        try {
            await navigator.clipboard.writeText(text);
            btn.textContent = 'Copied';
        } catch {
            // Older browsers: select the text so it can be copied by hand.
            if (el.select) { el.focus(); el.select(); }
            btn.textContent = 'Select all and copy';
        }
        setTimeout(function () { btn.innerHTML = label; }, 1500);
    });
})();
