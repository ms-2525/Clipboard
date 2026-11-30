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
