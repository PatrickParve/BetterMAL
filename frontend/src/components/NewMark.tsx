import './NewMark.css'

// The New marking's dot and word, in one place for every surface that marks
// something as new (add-update-notice design D11): an unseen Updates card, and
// the Settings page's update notice on the visit that sees it. The marking
// doesn't rest on colour alone (store-seen-updates-on-server design.md D9): it
// is this dot, the word "New", which is read out as part of whatever names the
// marked thing, and the accent edge each surface draws with --new-edge
// (index.css).
export function NewMark() {
  return (
    <span className="new-mark">
      <span className="new-mark__dot" aria-hidden="true" />
      New
    </span>
  )
}
