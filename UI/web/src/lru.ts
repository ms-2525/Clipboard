/**
 * Insertion-ordered LRU bounded by total BYTES, not entry count: one 20 MB table and one 20 KB
 * thumbnail must not cost the same slot. An entry bigger than half the budget is not kept at all,
 * so a single clip can never evict everything else.
 */
export class ByteLru<K, V> {
  private map = new Map<K, { value: V; bytes: number }>()
  private total = 0

  constructor(
    private readonly maxBytes: number,
    private readonly sizeOf: (value: V) => number,
  ) {}

  /** `undefined` = not cached; a stored `null` is a real answer ("this clip has none"). */
  get(key: K): V | undefined {
    const entry = this.map.get(key)
    if (!entry) return undefined
    this.map.delete(key)
    this.map.set(key, entry)
    return entry.value
  }

  set(key: K, value: V): void {
    this.delete(key)
    const bytes = this.sizeOf(value)
    if (bytes > this.maxBytes / 2) return
    this.map.set(key, { value, bytes })
    this.total += bytes
    while (this.total > this.maxBytes) {
      const oldest = this.map.keys().next()
      if (oldest.done) break
      this.delete(oldest.value)
    }
  }

  delete(key: K): void {
    const entry = this.map.get(key)
    if (!entry) return
    this.total -= entry.bytes
    this.map.delete(key)
  }

  get bytes(): number {
    return this.total
  }
}

/** JS strings are UTF-16: two bytes per char is the honest (upper) estimate. */
export const strBytes = (...parts: (string | null | undefined)[]): number => parts.reduce((sum, part) => sum + (part ? part.length * 2 : 0), 0)
