var LISTS_EDITOR_STYLES = `
  #listItemsList .lol-section {
    position: relative;
  }
  #listItemsList .lol-section::before {
    content: '';
    position: absolute;
    left: 0;
    top: 0;
    bottom: 4px;
    width: 3px;
    background: var(--bs-primary);
    pointer-events: none;
  }
  #listItemsList .section-title-input { min-width: 0; }
  #listItemsList :is(.section-toggle, .item-note-btn, .item-delete, .section-delete) {
    display: inline-flex !important;
    flex-shrink: 0;
    width: var(--lol-row-action-size, 2rem);
    height: var(--lol-row-action-size, 2rem);
  }
  #listItemsList :is(.section-toggle, .item-note-btn, .item-delete, .section-delete) > button {
    display: flex;
    align-items: center;
    justify-content: center;
    box-sizing: border-box;
    flex-shrink: 0;
    width: 100%;
    height: 100%;
    padding: 0;
  }
  #listItemsList .section-drop-target { outline: 2px solid var(--bs-primary); outline-offset: -2px; }
  .item-drag-card {
    -webkit-user-select: none;
    user-select: none;
  }
  .item-desc-input {
    min-width: 0;
  }
  .item-title-row {
    flex-basis: 100%;
  }
  .dated-item-row .item-title-row {
    order: 2;
  }
  .dated-item-row .item-note-btn,
  .dated-item-row .item-delete {
    order: 1;
  }
  .item-note-btn > button {
    transition: none;
  }
  .item-note-btn > button.btn-outline-info:hover,
  .item-note-btn > button.btn-outline-info:focus,
  .item-note-btn > button.btn-outline-info:active {
    background-color: transparent;
    color: var(--bs-info);
    border-color: var(--bs-info);
  }
  /* The Edit List "Category" picker: the dropdown button otherwise stretches to
     its column width. The component sizes the button to the WIDEST category
     title (stable across selections); here we let it hug that width but never
     exceed the column, so it cannot overlap the Image selector on a narrow
     screen (the title ellipsises instead). */
  #listEditPage .list-category-picker {
    width: fit-content;
    max-width: 100%;
  }
  #listEditPage .list-category-picker smd-image-dropdown {
    display: inline-block;
    width: auto;
    max-width: 100%;
  }
  #listEditPage .list-category-picker smd-image-dropdown .form-select {
    width: fit-content;
    max-width: 100%;
  }
  #listEditPage .list-category-picker smd-image-dropdown .menu {
    min-width: 100%;
  }
`;

function injectListEditStyles() {
  if (!document.getElementById("listEditPage")) return;
  injectStyleInto(LISTS_EDITOR_STYLES);
}

function injectCategoriesEditorStyles() {
  if (!document.getElementById("categoriesEditor")) return;
  injectStyleInto(LISTS_EDITOR_STYLES);
}
