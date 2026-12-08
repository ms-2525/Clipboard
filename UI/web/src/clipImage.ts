import { mergeAttributes, Node } from '@tiptap/core'

/** The same raster payloads the inbox keeps. Anything else must not become a request. */
const SAFE_SRC = /^data:image\/(?:png|jpe?g|gif|webp);base64,[a-z0-9+/=]+$/i

/**
 * A picture that was copied inside formatted text. TipTap's starter kit has no image,
 * so the editor was dropping every img while the inbox still painted it.
 */
export const ClipImage = Node.create({
  name: 'image',
  inline: true,
  group: 'inline',
  atom: true,
  draggable: false,
  selectable: true,
  addAttributes() {
    return {
      src: { default: null },
      alt: { default: null },
    }
  },
  parseHTML() {
    return [
      {
        tag: 'img[src]',
        getAttrs: (element) => {
          if (!(element instanceof HTMLElement)) return false
          const src = (element.getAttribute('src') ?? '').replace(/\s+/g, '')
          if (!SAFE_SRC.test(src)) return false
          return { src, alt: element.getAttribute('alt') }
        },
      },
    ]
  },
  renderHTML({ HTMLAttributes }) {
    return ['img', mergeAttributes(HTMLAttributes, { draggable: 'false', style: 'max-width:100%;height:auto' })]
  },
})
