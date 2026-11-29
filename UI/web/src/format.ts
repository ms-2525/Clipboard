/**
 * Clip.Host sends the stored local timestamp ("yyyy-MM-ddTHH:mm:ss.fff").
 * Today shows a clock, yesterday its word, the rest of the week a weekday,
 * older rows a short date — the design-language list meta grammar.
 */
export type TimeFormat = '24h' | '12h'

const pad = (value: number) => String(value).padStart(2, '0')

/**
 * Date formatters are built ONCE, at module scope. `toLocaleDateString('en-GB', …)` resolves the
 * locale on every call, which cost 163 ms per 1000-row render; constructing a formatter per row is
 * just as bad (80 ms). Hoisting the instances is the fix (3.7 ms). Locale stays 'en-GB' — this is a
 * performance change, not a localisation change.
 */
const weekdayFormat = new Intl.DateTimeFormat('en-GB', { weekday: 'short' })
const dayMonthFormat = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short' })
const dayMonthYearFormat = new Intl.DateTimeFormat('en-GB', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
})

function clock(when: Date, timeFormat: TimeFormat): string {
  const minutes = pad(when.getMinutes())
  if (timeFormat === '12h') {
    const hours = when.getHours() % 12 || 12
    return `${pad(hours)}:${minutes} ${when.getHours() < 12 ? 'AM' : 'PM'}`
  }
  return `${pad(when.getHours())}:${minutes}`
}

export function formatTime(value: string, timeFormat: TimeFormat = '24h', now = new Date()): string {
  if (!value) return ''
  const when = new Date(value)
  if (Number.isNaN(when.getTime())) return value

  const startOfDay = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime()
  const days = Math.round((startOfDay(now) - startOfDay(when)) / 86400000)

  if (days === 0) return clock(when, timeFormat)
  if (days === 1) return 'Yesterday'
  if (days > 1 && days < 7) return weekdayFormat.format(when)

  const date = dayMonthFormat.format(when)
  return when.getFullYear() === now.getFullYear() ? date : `${date} ${when.getFullYear()}`
}

/**
 * Bucket divider for the All/Images list: Today / Yesterday / Previous 7 days /
 * Previous 30 days / Older. Calendar-based (local midnight), newest first.
 * Future stamps group as Today so a clock skew never hides a row.
 */
export function dateBucket(value: string, now = new Date()): string {
  if (!value) return 'Older'
  const when = new Date(value)
  if (Number.isNaN(when.getTime())) return 'Older'
  const startOfDay = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime()
  const days = Math.round((startOfDay(now) - startOfDay(when)) / 86400000)
  if (days <= 0) return 'Today'
  if (days === 1) return 'Yesterday'
  if (days <= 7) return 'Previous 7 days'
  if (days <= 30) return 'Previous 30 days'
  return 'Older'
}

/**
 * Full provenance stamp for a list row: "24 Nov 2026, 21:25". Rows always carry the
 * date — a bare clock is ambiguous once the list holds more than one day.
 */
export function formatStamp(value: string, timeFormat: TimeFormat = '24h'): string {
  if (!value) return ''
  const when = new Date(value)
  if (Number.isNaN(when.getTime())) return value
  const date = dayMonthYearFormat.format(when)
  return `${date}, ${clock(when, timeFormat)}`
}
