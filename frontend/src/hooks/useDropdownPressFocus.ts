import { useEffect } from 'react'

// The attribute index.css keys on: a dropdown carrying it draws no focus ring.
const MARK = 'data-pointer-pick'

// Keys that are only modifiers: pressing one is not keyboard navigation. A
// Cmd-Tab to another app and back sends a lone Meta to the page, which should
// not bring a ring back; an Option-Tab, which reaches a dropdown in Safari,
// still sends its Tab.
const MODIFIER_KEYS = new Set(['Shift', 'Control', 'Alt', 'AltGraph', 'Meta', 'CapsLock', 'Fn'])

// The dropdown a press lands on: the dropdown itself, or the one a label
// around or for it focuses.
function pressedDropdown(target: EventTarget | null): HTMLSelectElement | null {
  if (!(target instanceof Element)) return null
  const select = target.closest('select')
  if (select !== null) return select
  const control = target.closest('label')?.control
  return control instanceof HTMLSelectElement ? control : null
}

// A dropdown keeps focus after a pick, and Chrome and Safari both count a
// dropdown opened with the pointer as keyboard-focused (:focus-visible), so
// their focus ring stayed on it after every pick until something else was
// clicked. A pointer press on a dropdown, or on its label, marks it with
// data-pointer-pick until the next key press, and index.css draws no focus
// ring on a marked dropdown, so the ring shows for keyboard focus only.
// Shortcuts (Cmd or Ctrl with a key) leave the mark too: they move no focus.
//
// One listener pair for every dropdown the app renders, overlays included, as
// the hover rule in index.css is one rule for all of them. Marks are taken off
// every dropdown at once, so none is left marked for a later Tab to reach.
// React never sets this attribute, so a re-render leaves it alone.
export function useDropdownPressFocus(): void {
  useEffect(() => {
    function handlePointerDown(event: PointerEvent) {
      pressedDropdown(event.target)?.setAttribute(MARK, '')
    }
    function handleKeyDown(event: KeyboardEvent) {
      if (event.metaKey || event.ctrlKey || MODIFIER_KEYS.has(event.key)) return
      for (const select of document.querySelectorAll(`select[${MARK}]`)) select.removeAttribute(MARK)
    }
    window.addEventListener('pointerdown', handlePointerDown, true)
    window.addEventListener('keydown', handleKeyDown, true)
    return () => {
      window.removeEventListener('pointerdown', handlePointerDown, true)
      window.removeEventListener('keydown', handleKeyDown, true)
    }
  }, [])
}
