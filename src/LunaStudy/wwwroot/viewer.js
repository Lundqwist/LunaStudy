// What Blazor cannot do with an element by itself.
window.lunaStudy = {
  showModal: dialog => dialog.showModal(),
  // The enlarged width of an image shown to fit: its own, but at least twice what is shown.
  largerWidth: image => Math.max(image.naturalWidth, 2 * image.clientWidth),
};
