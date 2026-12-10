export function show(dialog) {
    if (!dialog.open) dialog.showModal();
}

export function close(dialog) {
    if (dialog.open) dialog.close();
}

export function focusMilestone(id) {
    const card = document.getElementById(id);
    if (!card) return;
    card.focus({preventScroll: true});
    card.scrollIntoView({block: 'start'});
}
