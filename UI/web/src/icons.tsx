import type { ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import {
  Bell,
  Check,
  ChevronDown,
  ChevronRight,
  Clipboard,
  Code,
  CodeXml,
  Copy,
  Database,
  Download,
  ExternalLink,
  Folder,
  Highlighter,
  Info,
  Italic,
  Keyboard,
  LetterB,
  Link,
  List,
  MapPin,
  Minus,
  Monitor,
  Moon,
  Palette,
  Pencil,
  Plus,
  Redo2,
  Search,
  Settings,
  Strikethrough,
  Sun,
  Table,
  TextQuote,
  Trash,
  TriangleExclamationPoint,
  Underline,
  Undo2,
  X,
} from 'lucide-react'

// 1.84 renamed Bold, TriangleAlert, and Trash2; the old files re-export these.
const draw = (Icon: LucideIcon, size: number): ReactNode => (
  <Icon size={size} strokeWidth={1.5} absoluteStrokeWidth aria-hidden="true" />
)

export const IconSearch = () => draw(Search, 16)
export const IconInfo = () => draw(Info, 16)
export const IconClipboard = ({ size = 16 }: { size?: number }) => draw(Clipboard, size)
/** Empty-state art: three loose clip cards, drawn in Clip's 1.5 px stroke, never a font glyph. */
export const IconEmptyStack = ({ size = 28 }: { size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 28 28" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <rect x="5.5" y="8.5" width="15" height="15" rx="2.5" />
    <path d="M8.5 8.5V6.5A2 2 0 0 1 10.5 4.5h10a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2h-2" opacity="0.55" />
    <path d="M9.5 14h7M9.5 17.5h5" />
  </svg>
)
export const IconSun = () => draw(Sun, 16)
export const IconMoon = () => draw(Moon, 16)
export const IconMonitor = () => draw(Monitor, 16)
export const IconSettings = () => draw(Settings, 16)
export const IconEdit = () => draw(Pencil, 16)
export const IconPin = () => draw(MapPin, 12)
export const IconCheck = () => draw(Check, 13)
export const IconClose = () => draw(X, 16)
export const IconChevron = () => draw(ChevronDown, 12)
export const IconBold = () => draw(LetterB, 16)
export const IconItalic = () => draw(Italic, 16)
export const IconUnderline = () => draw(Underline, 16)
export const IconStrike = () => draw(Strikethrough, 16)
export const IconMinus = () => draw(Minus, 16)
export const IconPlus = () => draw(Plus, 16)
export const IconHighlight = () => draw(Highlighter, 16)
export const IconPalette = () => draw(Palette, 16)
export const IconCopy = () => draw(Copy, 13)
export const IconWarning = () => draw(TriangleExclamationPoint, 14)
export const IconLink = () => draw(Link, 16)
export const IconUndo = () => draw(Undo2, 16)
export const IconRedo = () => draw(Redo2, 16)
export const IconBulletList = () => draw(List, 16)

const Svg = ({ children, size = 16 }: { children: ReactNode; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    {children}
  </svg>
)

export const IconOrderedList = () => (
  <Svg>
    <path d="M7.2 3.2h6.3M7.2 8h6.3M7.2 12.5h6.3" />
    <g strokeWidth="1.15">
      <path d="M4.4 2.4v2.2M4.4 2.4l-.7.7" />
      <path d="M3.5 7.9c.1-.6.6-.9 1.1-.9" />
      <path d="M4.6 7c.4.1.6.3.6.7 0 .4-.6.5-1.2.8l-.6.6h1.9" />
      <path d="M3.6 11.5c.2-.3.5-.4.9-.4.5 0 .9.3.9.7" />
      <path d="M5.4 11.7c-.1.3-.3.5-.7.6.4.1.6.4.6.7 0 .5-.5.9-1.1.9-.4 0-.8-.1-1-.4" />
    </g>
  </Svg>
)
export const IconInlineCode = () => draw(Code, 16)
export const IconCodeBlock = () => draw(CodeXml, 16)
export const IconTaskList = () => (
  <Svg>
    <rect x="2.3" y="2.9" width="3.7" height="3.7" rx="1" />
    <path d="M3.5 4.9l.7.7 1.2-1.4" />
    <path d="M7.7 4.8h6M7.7 9.2h6M2.7 12.4h11" />
  </Svg>
)
export const IconQuote = () => draw(TextQuote, 16)
export const IconTable = () => draw(Table, 16)
export const IconAddRow = () => (
  <Svg>
    <rect x="2.2" y="2.2" width="6" height="2.6" rx="1" />
    <rect x="2.2" y="6.4" width="6" height="2.6" rx="1" />
    <path d="M12.5 7.8v4.8M10.1 10.2h4.8" />
  </Svg>
)
export const IconTrash = () => draw(Trash, 16)
export const IconDownload = () => draw(Download, 16)
export const IconOpen = () => draw(ExternalLink, 16)
export const IconFolder = () => draw(Folder, 16)
export const IconChevronRight = () => draw(ChevronRight, 12)
export const IconBell = () => draw(Bell, 16)
export const IconDatabase = () => draw(Database, 16)
export const IconKeyboard = () => draw(Keyboard, 16)
