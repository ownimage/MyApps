// <lol-list-items> — the ListOfLists list-edit Items list (light DOM).
//
// Data-driven: the host sets
//   items    = [{ description, done, note, noteOpen, date }, ...]
//   Section entries are {type:'section', id, title, collapsed}; their following
//   items carry sectionId. Each .lol-entry wraps a whole draggable unit, so
//   notes move with their item and sections move with every child (even hidden).
//   viewOnly = boolean (or the `view-only` attribute) — view mode: no drag handle
//              and NO delete button, the description input is READONLY, but the
//              done checkbox and the note (pencil) button/text stay LIVE.
// and the component renders one row per item plus its collapsible note row.
// The host is `#listItemsList` and every row keeps the ids/classes the
// regression suite targets: .item-row / .item-drag-card / .drag-handle /
// .item-done-cb / .item-desc-input / .item-note-btn / #itemNoteRow<i>.
//
// Events (bubble + composed):
//   lol-list-item-change      — detail { index, field, value }  (done|description|note)
//   lol-list-item-note-toggle — detail { index, open }
//   lol-list-item-delete      — detail { index }


function lolListItemsEscape(str) {
  return String(str).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

class LolListItems extends HTMLElement {
  static get observedAttributes() {
    return ['view-only', 'dated'];
  }

  constructor() {
    super();
    this._items = [];
    this._bound = false;
  }

  get items() {
    return this._items;
  }

  set items(list) {
    this._items = Array.isArray(list) ? list : [];
    if (this.isConnected) this._render();
  }

  get viewOnly() {
    return this.hasAttribute('view-only');
  }

  get dated() {
    return this.hasAttribute('dated');
  }

  set viewOnly(value) {
    if (value) this.setAttribute('view-only', '');
    else this.removeAttribute('view-only');
  }

  connectedCallback() {
    this.classList.add("d-block");
    if (!this._bound) {
      this._bound = true;
      this.addEventListener('change', (e) => this._onChange(e));
      this.addEventListener('input', (e) => this._onInput(e));
      this.addEventListener('click', (e) => this._onClick(e));
      this.addEventListener('smd-date-picker-change', (e) => this._onDateChange(e));
    }
    this._render();
  }

  disconnectedCallback() {
    if (this._buttonSizeObserver) this._buttonSizeObserver.disconnect();
  }

  _observeButtonSize() {
    // Use the actual themed field height, including its font, padding and
    // borders. One shared size keeps SVG and font icons from sizing buttons.
    if (this._buttonSizeObserver) this._buttonSizeObserver.disconnect();
    const field = this.querySelector('.item-desc-input, .section-title-input');
    if (!field) return;
    if (!this._buttonSizeObserver) this._buttonSizeObserver = new ResizeObserver(() => this._syncButtonSize());
    this._buttonSizeObserver.observe(field);
    this._syncButtonSize();
  }

  _syncButtonSize() {
    const field = this.querySelector('.item-desc-input, .section-title-input');
    if (!field) return;
    const height = field.getBoundingClientRect().height;
    if (height > 2) this.style.setProperty('--lol-row-action-size', (height - 2) + 'px');
  }

  attributeChangedCallback() {
    if (this._bound) this._render();
  }

  _indexFrom(node) {
    const row = node && node.closest ? node.closest('[data-item-index]') : null;
    if (!row) return -1;
    const index = parseInt(row.getAttribute('data-item-index'), 10);
    return isNaN(index) ? -1 : index;
  }

  _noteOpen(item) {
    if (!item) return false;
    return item.noteOpen === undefined ? !!item.note : !!item.noteOpen;
  }

  _dispatch(type, detail) {
    this.dispatchEvent(new CustomEvent(type, { bubbles: true, composed: true, detail: detail }));
  }

  _onChange(e) {
    const target = e.target;
    if (!target || !target.classList || !target.classList.contains('item-done-cb')) return;
    const index = this._indexFrom(target);
    if (index < 0) return;
    this._dispatch('lol-list-item-change', { index: index, field: 'done', value: !!target.checked });
  }

  _onDateChange(e) {
    const picker = e.target && e.target.closest ? e.target.closest('smd-date-picker') : null;
    const index = this._indexFrom(picker);
    if (index >= 0) this._dispatch('lol-list-item-change', { index: index, field: 'date', value: picker.value || '' });
  }

  _onInput(e) {
    const target = e.target;
    if (!target || !target.classList) return;
    if (target.classList.contains('section-title-input')) {
      this._dispatch('lol-list-item-change', {index:this._indexFrom(target), field:'title', value:target.value});
      return;
    }
    if (target.classList.contains('item-desc-input')) {
      this._dispatch('lol-list-item-change', { index: this._indexFrom(target), field: 'description', value: target.value });
      return;
    }
    if (target.closest && target.closest('.item-note-row')) {
      const index = this._indexFrom(target);
      const btn = this.querySelector('.item-row[data-item-index="' + index + '"] .item-note-btn > button');
      if (btn) {
        const hasNote = !!target.value;
        btn.classList.toggle('btn-outline-info', hasNote);
        btn.classList.toggle('btn-info', !hasNote);
      }
      this._dispatch('lol-list-item-change', { index: index, field: 'note', value: target.value });
    }
  }

  _onClick(e) {
    const target = e.target;
    if (!target || !target.closest) return;
    const toggle = target.closest('.section-toggle');
    if (toggle) {
      const index = this._indexFrom(toggle);
      const item = this._items[index];
      item.collapsed = !item.collapsed;
      this._dispatch('lol-list-item-change', {index, field:'collapsed', value:item.collapsed});
      toggle.closest('.lol-section').querySelector('.lol-section-items').hidden = item.collapsed;
      this._syncSectionToggle(toggle, item.collapsed);
      return;
    }
    const noteBtn = target.closest('.item-note-btn');
    if (noteBtn) {
      const index = this._indexFrom(noteBtn);
      const noteRow = this.querySelector('#itemNoteRow' + index);
      if (noteRow) {
        const hidden = noteRow.classList.toggle('d-none');
        this._dispatch('lol-list-item-note-toggle', { index: index, open: !hidden });
      }
      return;
    }
    const deleteBtn = target.closest('.item-delete, .section-delete');
    if (deleteBtn && deleteBtn.closest('[data-item-index]')) {
      this._dispatch('lol-list-item-delete', { index: this._indexFrom(deleteBtn) });
    }
  }

  _render() {
    const viewOnly = this.viewOnly;
    const dated = this.dated;
    // In view mode only the DESCRIPTION input is locked: the done checkbox and
    // the note button/text stay live so lists can be ticked/annotated while
    // viewing. The drag handle and the delete button are dropped entirely.
    const ro = viewOnly ? 'readonly' : '';
    const items = this._items || [];
    let html = '';
    let sectionOpen = false;
    items.forEach((item, i) => {
      if (sectionOpen && (item.type === 'section' || item.sectionId !== sectionOpen)) {
        html += '</div></div>';
        sectionOpen = false;
      }
      if (item.type === 'section') {
        sectionOpen = item.id;
        const children = items.filter(child => child.type !== 'section' && child.sectionId === item.id);
        html += '<div class="lol-entry lol-section" data-section-id="' + lolListItemsEscape(item.id) + '" data-entry-index="' + i + '">' +
          '<div class="section-row d-flex align-items-center gap-2 px-2 py-1 mb-1" data-item-index="' + i + '">' +
          (viewOnly ? '' : '<smd-draghandle class="drag-handle"></smd-draghandle>') +
          '<smd-checkbox class="section-done-cb" disabled aria-label="Section complete" ' + (children.length && children.every(child => child.done) ? 'checked' : '') + '></smd-checkbox>' +
          '<smd-button variant="info" size="small" class="section-toggle" aria-label="Toggle section" icon="fa-solid fa-caret-' + (item.collapsed ? 'right' : 'down') + '"></smd-button>' +
          '<smd-input class="form-control section-title-input flex-grow-1" placeholder="Section title" value="' + lolListItemsEscape(item.title || '') + '" ' + ro + '></smd-input>' +
          (viewOnly ? '' : '<smd-button variant="danger" size="small" class="section-delete" aria-label="Delete section" title="Delete section" icon="fa-solid fa-trash-can"></smd-button>') +
          '</div><div class="lol-section-items"' + (item.collapsed ? ' hidden' : '') + '>';
        return;
      }
      const note = item.note || '';
      const handle = viewOnly ? '' : '<smd-draghandle class="drag-handle"></smd-draghandle>';
      const del = viewOnly ? '' : '<smd-button variant="danger" size="small" class="item-delete flex-shrink-0" aria-label="Delete" title="Delete" icon="fa-solid fa-trash-can"></smd-button>';
      const date = item.date || (dated && typeof getTodayStr === 'function' ? getTodayStr() : '');
      const datePicker = dated && !viewOnly
        ? '<smd-date-picker class="item-date-picker flex-grow-1" value="' + lolListItemsEscape(date) + '" format="Y-m-d" alt-format="Y-m-d" no-clear></smd-date-picker>'
        : '';
      const title = dated && viewOnly ? (date + (item.description ? ' ' + item.description : '')) : (item.description || '');
      const titleClass = dated && !viewOnly ? ' item-title-row w-100' : '';
      const rowClass = dated && !viewOnly ? ' dated-item-row flex-wrap' : ' flex-nowrap';
      html +=
        '<div class="lol-entry lol-item" data-entry-index="' + i + '">' +
        '<div class="d-flex align-items-center gap-2 mb-1 item-row item-drag-card user-select-none rounded px-2 py-1' + rowClass + '" data-item-index="' + i + '">' +
          handle +
          '<smd-checkbox class="item-done-cb" id="itemDone' + i + '" ' + (item.done ? 'checked' : '') + '></smd-checkbox>' +
          datePicker +
          '<smd-input class="form-control item-desc-input flex-grow-1' + titleClass + '" value="' + lolListItemsEscape(title) + '" ' + ro + ' placeholder="Item description"></smd-input>' +
          '<smd-button variant="info" size="small" class="item-note-btn flex-shrink-0" aria-label="Note" title="Note" icon="fa-solid fa-pencil"></smd-button>' +
          del +
        '</div>' +
        '<div class="item-note-row mb-1 ms-4' + (this._noteOpen(item) ? '' : ' d-none') + '" id="itemNoteRow' + i + '" data-item-index="' + i + '">' +
          '<textarea class="form-control" rows="2" placeholder="Note">' + lolListItemsEscape(note) + '</textarea>' +
        '</div></div>';
    });
    if (sectionOpen) html += '</div></div>';
    this.innerHTML = html;
    this.querySelectorAll('.item-note-btn').forEach(host => {
      const hasNote = !!items[this._indexFrom(host)].note;
      host.querySelector('button').classList.toggle('btn-outline-info', hasNote);
      host.querySelector('button').classList.toggle('btn-info', !hasNote);
    });
    this.querySelectorAll('.section-toggle').forEach(toggle => {
      this._syncSectionToggle(toggle, items[this._indexFrom(toggle)].collapsed);
    });
    this._observeButtonSize();
  }

  _syncSectionToggle(toggle, collapsed) {
    toggle.setAttribute('icon', 'fa-solid fa-caret-' + (collapsed ? 'right' : 'down'));
    // smd-button mirrors the accessible label; expansion belongs to the actual
    // focusable control, and must stay in sync without replacing that button.
    toggle.querySelector('button').setAttribute('aria-expanded', String(!collapsed));
  }

  updateSectionCompletion() {
    this.querySelectorAll('.lol-section').forEach(section => {
      const children = this._items.filter(item => item.type !== 'section' && item.sectionId === section.dataset.sectionId);
      section.querySelector('.section-done-cb').checked = !!children.length && children.every(item => item.done);
    });
  }
}

if (!window.customElements.get('lol-list-items')) {
  window.customElements.define('lol-list-items', LolListItems);
}
window.LolListItems = LolListItems;
