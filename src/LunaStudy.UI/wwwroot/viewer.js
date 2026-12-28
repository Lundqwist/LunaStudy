// What Blazor cannot do with an element by itself.
window.lunaStudy = {
  showModal: dialog => dialog.showModal(),
  // The enlarged width of an image shown to fit: its own, but at least twice what is shown.
  largerWidth: image => Math.max(image.naturalWidth, 2 * image.clientWidth),
  scrolled: () => scrollY,
  // Moves the focus in the notes, and the page with it.
  moveTo: (id, how, at) => {
    const element = document.getElementById(id);
    if (how === 'top' || how === 'back') scrollTo(0, how === 'top' ? 0 : at);
    if (!element) return;
    element.focus({ preventScroll: true });
    if (how === 'hit') (element.querySelector('mark') ?? element).scrollIntoView({ block: 'center' });
    else if (how === 'start') element.scrollIntoView({ block: 'start' });
    else if (how === 'back') element.scrollIntoView({ block: 'nearest' });
  },
};

// A finger pans the larger image by scrolling it. A mouse cannot, so its dragging is done here.
(() => {
  let drag = null;

  addEventListener('pointerdown', e => {
    drag = null;
    if (e.pointerType !== 'mouse' || e.button !== 0 || !e.target.matches('.image-viewer-stage.large img')) return;
    const stage = e.target.parentElement;
    drag = { image: e.target, stage, x: e.clientX, y: e.clientY, left: stage.scrollLeft, top: stage.scrollTop, moved: false };
  });

  addEventListener('pointermove', e => {
    if (!drag || !(e.buttons & 1)) return;
    const x = e.clientX - drag.x;
    const y = e.clientY - drag.y;
    // A hand that moves a little while clicking still clicks.
    if (!drag.moved && Math.hypot(x, y) < 5) return;
    drag.moved = true;
    drag.stage.scrollLeft = drag.left - x;
    drag.stage.scrollTop = drag.top - y;
  });

  // Letting go after a drag is not a click. Caught here, before Blazor hears of it.
  addEventListener('click', e => {
    if (drag?.moved && e.target === drag.image) e.stopPropagation();
    drag = null;
  }, true);

  // Turning a tablet with its keyboard open can leave the field one types in outside the part that shows.
  const showField = () => requestAnimationFrame(() => {
    const field = document.activeElement;
    if (field?.matches('input, textarea')) field.scrollIntoView({ block: 'nearest' });
  });
  addEventListener('resize', showField);
  visualViewport?.addEventListener('resize', showField);
})();
