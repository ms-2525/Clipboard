import type { ReactNode } from 'react'
import { IconWarning } from './icons'

interface Props {
  title: string
  description: string
  /** Keep editing, and a click on the dimmed editor behind the card. */
  onBack: () => void
  /** Keycap hint under the description, e.g. Enter / Esc. */
  hint: ReactNode
  /** Right-hand buttons; the primary one carries autoFocus so Enter picks it. */
  children: ReactNode
}

/** The editor's question card (leave / save-as-text). Lives inside the editor dialog, so Esc stays with its cascade. */
export function EditorConfirm({ title, description, onBack, hint, children }: Props) {
  return (
    <>
      <div className="overlay" onClick={onBack} />
      <div className="dialog confirm" role="alertdialog" aria-modal="true" aria-labelledby="editor-confirm-title" aria-describedby="editor-confirm-desc">
        <div className="dialog-head">
          <span className="confirm-icon" aria-hidden="true">
            <IconWarning />
          </span>
          <div className="grow">
            <h2 id="editor-confirm-title" className="t-title">{title}</h2>
            <p id="editor-confirm-desc" className="t-sec">{description}</p>
            <p className="t-meta" style={{ marginTop: 8 }}>{hint}</p>
          </div>
        </div>
        <div className="dialog-foot">
          <button className="btn ghost" onClick={onBack}>
            Keep editing
          </button>
          <span style={{ flex: 1 }} />
          {children}
        </div>
      </div>
    </>
  )
}
