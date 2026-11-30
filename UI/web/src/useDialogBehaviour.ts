import type { RefObject } from 'react'

/** Radix still closes; this only keeps the same keystroke from the window key matrix. */
export function stopDialogEscape(event: { stopPropagation(): void }): void {
  event.stopPropagation()
}

/**
 * Focus the opener when it is still connected. Otherwise focus the row the caller names.
 * The selector stays at the call site; it is the contract with the row component.
 */
export function focusOnDialogClose(
  event: Event,
  returnFocus: RefObject<HTMLElement | null> | undefined,
  rowSelector: string,
): void {
  event.preventDefault()
  const target = returnFocus?.current?.isConnected
    ? returnFocus.current
    : document.querySelector<HTMLElement>(rowSelector)
  target?.focus()
}
