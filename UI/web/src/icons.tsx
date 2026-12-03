import type { ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import {
  ALargeSmall,
  Bell,
  Bold,
  CaseSensitive,
  Check,
  ChevronDown,
  ChevronRight,
  Clipboard,
  Code,
  Copy,
  Database,
  Download,
  ExternalLink,
  FoldHorizontal,
  Folder,
  Heading1,
  Heading2,
  Heading3,
  Highlighter,
  Image as ImageGlyph,
  Info,
  Italic,
  Keyboard,
  Link,
  Unlink,
  List,
  ListOrdered,
  ListTodo,
  MapPin,
  Minus,
  Monitor,
  Moon,
  Palette,
  Pencil,
  Pilcrow,
  Plus,
  Redo2,
  RemoveFormatting,
  Rows2PlusBottom,
  Search,
  Settings,
  SquareCode,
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
export const IconImage = ({ size = 16 }: { size?: number }) => draw(ImageGlyph, size)
/**
 * The app logo's glyph, drawn on the 256 grid Assets\clip.ico is generated from, so the topbar mark is the
 * same drawing as the tray and taskbar icon. The orange tile is the .brand-mark box behind it.
 */
export const LogoGlyph = ({ size = 28 }: { size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 256 256" aria-hidden="true">
    <rect x="66" y="64" width="124" height="152" rx="18" fill="var(--on-accent)" />
    <rect x="89" y="31" width="78" height="60" rx="27" fill="var(--accent)" />
    <rect x="98" y="40" width="60" height="42" rx="18" fill="var(--on-accent)" />
    <g fill="var(--accent-soft)">
      <rect x="94" y="110" width="68" height="16" rx="8" />
      <rect x="94" y="142" width="68" height="16" rx="8" />
      <rect x="94" y="174" width="42" height="16" rx="8" />
    </g>
  </svg>
)
/** Empty-state art: Lucide's stacked cards, in the same 1.5 px stroke as every other icon. */
export const IconEmptyStack = ({ size = 28 }: { size?: number }) => draw(Copy, size)
export const IconSun = () => draw(Sun, 16)
export const IconMoon = () => draw(Moon, 16)
export const IconMonitor = () => draw(Monitor, 16)
export const IconSettings = () => draw(Settings, 16)
export const IconEdit = () => draw(Pencil, 16)
export const IconPin = () => draw(MapPin, 12)
export const IconCheck = () => draw(Check, 13)
export const IconClose = () => draw(X, 16)
export const IconChevron = () => draw(ChevronDown, 12)
export const IconBold = () => draw(Bold, 16)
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
/** Row-menu and link-card sizes of the same glyphs. */
export const IconLinkSmall = () => draw(Link, 13)
export const IconUnlink = () => draw(Unlink, 13)
export const IconExternal = () => draw(ExternalLink, 11)
export const IconUndo = () => draw(Undo2, 16)
export const IconRedo = () => draw(Redo2, 16)
export const IconBulletList = () => draw(List, 16)

export const IconOrderedList = () => draw(ListOrdered, 16)
export const IconInlineCode = () => draw(Code, 16)
export const IconCodeBlock = () => draw(SquareCode, 16)
export const IconTaskList = () => draw(ListTodo, 16)
export const IconHeading1 = () => draw(Heading1, 16)
export const IconHeading2 = () => draw(Heading2, 16)
export const IconHeading3 = () => draw(Heading3, 16)
export const IconFont = () => draw(ALargeSmall, 16)
export const IconCase = () => draw(CaseSensitive, 16)
export const IconClearFormat = () => draw(RemoveFormatting, 16)
export const IconPilcrow = () => draw(Pilcrow, 16)
export const IconSingleLine = () => draw(FoldHorizontal, 16)
export const IconQuote = () => draw(TextQuote, 16)
export const IconTable = () => draw(Table, 16)
export const IconAddRow = () => draw(Rows2PlusBottom, 16)
export const IconTrash = () => draw(Trash, 16)
export const IconDownload = () => draw(Download, 16)
export const IconOpen = () => draw(ExternalLink, 16)
export const IconFolder = () => draw(Folder, 16)
export const IconChevronRight = () => draw(ChevronRight, 12)
export const IconBell = () => draw(Bell, 16)
export const IconDatabase = () => draw(Database, 16)
export const IconKeyboard = () => draw(Keyboard, 16)
