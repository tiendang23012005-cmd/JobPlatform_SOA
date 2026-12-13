// Cuộn và focus tới ô nhập có id = "f-" + fieldKey (mục lục rà soát hồ sơ).
export function focusField(key) {
    const el = document.getElementById('f-' + key);
    if (!el) return false;
    el.scrollIntoView({ behavior: 'smooth', block: 'center' });
    setTimeout(() => el.focus({ preventScroll: true }), 350);
    el.classList.add('jp-flash');
    setTimeout(() => el.classList.remove('jp-flash'), 1800);
    return true;
}
