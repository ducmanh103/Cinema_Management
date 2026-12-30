(() => {
    const action = document.querySelector('.mobile-purchase');
    if (!action || !window.IntersectionObserver) return;
    const sessions = document.getElementById('filmSessions');
    const actions = document.querySelector('.detail-actions');
    // Do not cover the booking controls, review inputs or chat while in use.
    const update = () => {
        const rect = sessions.getBoundingClientRect();
        action.hidden = actions.getBoundingClientRect().bottom > 60 ||
            (rect.top < innerHeight - 64 && rect.bottom > 60) ||
            document.activeElement.matches('textarea,input,select') ||
            document.querySelector('#chatbot-panel.active') !== null;
    };
    const observer = new IntersectionObserver(update, {rootMargin:'-60px 0px -64px'});
    observer.observe(actions);
    observer.observe(sessions);
    document.addEventListener('focusin', update);
    document.addEventListener('focusout', () => requestAnimationFrame(update));
})();
