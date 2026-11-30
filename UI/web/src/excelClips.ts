import type { ClipItem } from './host'

/**
 * Real Excel captures from the sample history, lifted verbatim.
 * They carry what a real copy carries: every look in a <style> class (.xlNN) and never inline,
 * `<col width>` / `<tr height>` dimensions, and `########` as literal cell text for a narrow column.
 * Served by `?mock=excel` so the grid-fidelity tests run on real bytes.
 *
 * The last two are the sample Book2 captures (ids 59 and 57) that reproduced the report "copied
 * cells are not showing": Excel declared `border:none` on every cell and no rule anywhere, so the
 * grid had no boundaries. They are the last two rows of `?mock=excel`.
 */
export interface ExcelClipFixture {
  item: ClipItem
  html: string
  text: string
}

export const EXCEL_CLIPS: ExcelClipFixture[] = [
  {
    item: {
      id: 53,
      kind: 'text',
      app: 'EXCEL',
      title: 'Excel capture 53',
      time: '2026-11-28T11:57:48.230',
      pinned: false,
      tabId: null,
      text: "13-Jun-20\t (66,66,666)\tMoney received on 13 June 20\r\n13-Jun-20\t (77,77,777)\tMoney received on 13 June 20\r\n",
      hasImage: false,
      hasHtml: true,
      hasRtf: true,
      formats: ['Biff12', 'Biff8', 'HTML Format', 'UnicodeText', 'Rich Text Format'],
      tags: ['spreadsheet'],
      truncated: false,
      remainingChars: 0,
      sizeBytes: 104
    },
    html: "Version:1.0\r\nStartHTML:0000000105\r\nEndHTML:0000003197\r\nStartFragment:0000002440\r\nEndFragment:0000003145\r\n\r\n\u003Chtml xmlns:v=\u0022urn:schemas-microsoft-com:vml\u0022\r\nxmlns:o=\u0022urn:schemas-microsoft-com:office:office\u0022\r\nxmlns:x=\u0022urn:schemas-microsoft-com:office:excel\u0022\r\nxmlns=\u0022http://www.w3.org/TR/REC-html40\u0022\u003E\r\n\r\n\u003Chead\u003E\r\n\u003Cmeta http-equiv=Content-Type content=\u0022text/html; charset=utf-8\u0022\u003E\r\n\u003Cmeta name=ProgId content=Excel.Sheet\u003E\r\n\u003Cmeta name=Generator content=\u0022Microsoft Excel 15\u0022\u003E\r\n\u003Clink id=Main-File rel=Main-File\r\nhref=\u0022file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip.htm\u0022\u003E\r\n\u003Clink rel=File-List\r\nhref=\u0022file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip_filelist.xml\u0022\u003E\r\n\u003Cstyle\u003E\r\n\u003C!--table\r\n\t{mso-displayed-decimal-separator:\u0022\\.\u0022;\r\n\tmso-displayed-thousand-separator:\u0022\\,\u0022;}\r\n@page\r\n\t{margin:.75in .7in .75in .7in;\r\n\tmso-header-margin:.3in;\r\n\tmso-footer-margin:.3in;}\r\ntr\r\n\t{mso-height-source:auto;}\r\ncol\r\n\t{mso-width-source:auto;}\r\nbr\r\n\t{mso-data-placement:same-cell;}\r\ntd\r\n\t{padding-top:1px;\r\n\tpadding-right:1px;\r\n\tpadding-left:1px;\r\n\tmso-ignore:padding;\r\n\tcolor:black;\r\n\tfont-size:11.0pt;\r\n\tfont-weight:400;\r\n\tfont-style:normal;\r\n\ttext-decoration:none;\r\n\tfont-family:\u0022Aptos Narrow\u0022, sans-serif;\r\n\tmso-font-charset:0;\r\n\tmso-number-format:General;\r\n\ttext-align:general;\r\n\tvertical-align:bottom;\r\n\tborder:none;\r\n\tmso-background-source:auto;\r\n\tmso-pattern:auto;\r\n\tmso-protection:locked visible;\r\n\twhite-space:nowrap;\r\n\tmso-rotate:0;}\r\n.xl67\r\n\t{font-size:10.0pt;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n.xl68\r\n\t{font-size:10.0pt;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tmso-number-format:\u0022Medium Date\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n.xl69\r\n\t{font-size:10.0pt;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n--\u003E\r\n\u003C/style\u003E\r\n\u003C/head\u003E\r\n\r\n\u003C!--comp--\u003E\u003C!--for--\u003E\u003C!--it--\u003E\u003C!--comp--\u003E\u003C!--for--\u003E\u003C!--it--\u003E\u003C!--comp--\u003E\u003C!--for--\u003E\u003C!--it--\u003E\u003C!--if--\u003E\u003C!--/it--\u003E\u003C!--/for--\u003E\u003C!--/comp--\u003E\u003C!--/if--\u003E\u003C!--/it--\u003E\u003C!--/for--\u003E\u003C!--/comp--\u003E\u003C!--/it--\u003E\u003C!--it--\u003E\u003C!--if--\u003E\u003C!--/if--\u003E\u003C!--/it--\u003E\u003C!--/for--\u003E\u003C!--/comp--\u003E\r\n\r\n\u003Cbody link=\u0022#467886\u0022 vlink=\u0022#96607D\u0022\u003E\r\n\r\n\u003Ctable border=0 cellpadding=0 cellspacing=0 width=192 style=\u0027border-collapse:\r\n collapse;width:144pt\u0027\u003E\r\n\u003C!--StartFragment--\u003E\r\n \u003Ccol width=64 span=3 style=\u0027width:48pt\u0027\u003E\r\n \u003Ctr height=19 style=\u0027height:14.5pt\u0027\u003E\r\n  \u003Ctd height=19 class=xl68 align=right width=64 style=\u0027height:14.5pt;\r\n  width:48pt\u0027\u003E13-Jun-20\u003C/td\u003E\r\n  \u003Ctd class=xl67 align=center width=64 style=\u0027border-left:none;width:48pt\u0027\u003E########\u003C/td\u003E\r\n  \u003Ctd class=xl69 width=64 style=\u0027border-left:none;width:48pt\u0027\u003EMoney received on\r\n  13 June 20\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=19 style=\u0027height:14.5pt\u0027\u003E\r\n  \u003Ctd height=19 class=xl68 align=right style=\u0027height:14.5pt;border-top:none\u0027\u003E13-Jun-20\u003C/td\u003E\r\n  \u003Ctd class=xl67 align=center style=\u0027border-top:none;border-left:none\u0027\u003E########\u003C/td\u003E\r\n  \u003Ctd class=xl69 style=\u0027border-top:none;border-left:none\u0027\u003EMoney received on 13\r\n  June 20\u003C/td\u003E\r\n \u003C/tr\u003E\r\n\u003C!--EndFragment--\u003E\r\n\u003C/table\u003E\r\n\r\n\u003C/body\u003E\r\n\r\n\u003C/html\u003E\r",
    text: "13-Jun-20\t (66,66,666)\tMoney received on 13 June 20\r\n13-Jun-20\t (77,77,777)\tMoney received on 13 June 20\r\n"
  },
  {
    item: {
      id: 51,
      kind: 'text',
      app: 'EXCEL',
      title: 'Excel capture 51',
      time: '2026-11-28T11:55:24.719',
      pinned: false,
      tabId: null,
      text: " Months \tDate\t Amount \tRemarks\r\n\t03-Jan-19\t 11,11,111 \tMoney Given\r\n\t02-May-19\t 22,22,222 \tMoney Given\r\n 17.57 \t13-Jun-20\t 33,33,333 \tInterest @1.4%  till 13 June 20\r\n 13.60 \t13-Jun-20\t 44,44,444 \tInterest @1.4%  till 13 June 20\r\n\t13-Jun-20\t 55,55,555 \tBalance as on 13 June 20\r\n\t13-Jun-20\t (66,66,666)\tMoney received on 13 June 20\r\n\t13-Jun-20\t (77,77,777)\tMoney received on 13 June 20\r\n",
      hasImage: false,
      hasHtml: true,
      hasRtf: true,
      formats: ['Biff12', 'Biff8', 'HTML Format', 'UnicodeText', 'Rich Text Format'],
      tags: ['spreadsheet'],
      truncated: false,
      remainingChars: 0,
      sizeBytes: 383
    },
    html: "Version:1.0\r\nStartHTML:0000000207\r\nEndHTML:0000009776\r\nStartFragment:0000005624\r\nEndFragment:0000009724\r\nSourceURL:file:///C:/Users/You/AppData/Local/Microsoft/Windows/INetCache/Content.MSO/C74E6BE9.xlsx\r\n\r\n\u003Chtml xmlns:v=\u0022urn:schemas-microsoft-com:vml\u0022\r\nxmlns:o=\u0022urn:schemas-microsoft-com:office:office\u0022\r\nxmlns:x=\u0022urn:schemas-microsoft-com:office:excel\u0022\r\nxmlns=\u0022http://www.w3.org/TR/REC-html40\u0022\u003E\r\n\r\n\u003Chead\u003E\r\n\u003Cmeta http-equiv=Content-Type content=\u0022text/html; charset=utf-8\u0022\u003E\r\n\u003Cmeta name=ProgId content=Excel.Sheet\u003E\r\n\u003Cmeta name=Generator content=\u0022Microsoft Excel 15\u0022\u003E\r\n\u003Clink id=Main-File rel=Main-File\r\nhref=\u0022file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip.htm\u0022\u003E\r\n\u003Clink rel=File-List\r\nhref=\u0022file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip_filelist.xml\u0022\u003E\r\n\u003Cstyle\u003E\r\n\u003C!--table\r\n\t{mso-displayed-decimal-separator:\u0022\\.\u0022;\r\n\tmso-displayed-thousand-separator:\u0022\\,\u0022;}\r\n@page\r\n\t{margin:.75in .7in .75in .7in;\r\n\tmso-header-margin:.3in;\r\n\tmso-footer-margin:.3in;}\r\ntr\r\n\t{mso-height-source:auto;}\r\ncol\r\n\t{mso-width-source:auto;}\r\nbr\r\n\t{mso-data-placement:same-cell;}\r\ntd\r\n\t{padding-top:1px;\r\n\tpadding-right:1px;\r\n\tpadding-left:1px;\r\n\tmso-ignore:padding;\r\n\tcolor:black;\r\n\tfont-size:11.0pt;\r\n\tfont-weight:400;\r\n\tfont-style:normal;\r\n\ttext-decoration:none;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tmso-number-format:General;\r\n\ttext-align:general;\r\n\tvertical-align:bottom;\r\n\tborder:none;\r\n\tmso-background-source:auto;\r\n\tmso-pattern:auto;\r\n\tmso-protection:locked visible;\r\n\twhite-space:nowrap;\r\n\tmso-rotate:0;}\r\n.xl65\r\n\t{font-size:10.0pt;\r\n\tvertical-align:middle;}\r\n.xl66\r\n\t{font-size:10.0pt;\r\n\tfont-weight:700;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\ttext-align:center;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#D9D9D9;\r\n\tmso-pattern:black none;}\r\n.xl67\r\n\t{font-size:10.0pt;\r\n\tfont-weight:700;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0\\.00_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\.00\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\ttext-align:center;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#D9D9D9;\r\n\tmso-pattern:black none;}\r\n.xl68\r\n\t{font-size:10.0pt;\r\n\tfont-weight:700;\r\n\tmso-number-format:\u0022Medium Date\u0022;\r\n\ttext-align:center;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#D9D9D9;\r\n\tmso-pattern:black none;}\r\n.xl69\r\n\t{font-size:10.0pt;\r\n\tfont-weight:700;\r\n\ttext-align:center;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#D9D9D9;\r\n\tmso-pattern:black none;}\r\n.xl70\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n.xl71\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0\\.00_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\.00\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n.xl72\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022Medium Date\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n.xl73\r\n\t{font-size:10.0pt;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n.xl74\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#CAEDFB;\r\n\tmso-pattern:black none;}\r\n.xl75\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#DAF2D0;\r\n\tmso-pattern:black none;}\r\n.xl76\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0\\.00_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\.00\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#DAF2D0;\r\n\tmso-pattern:black none;}\r\n.xl77\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022Medium Date\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#DAF2D0;\r\n\tmso-pattern:black none;}\r\n.xl78\r\n\t{font-size:10.0pt;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#DAF2D0;\r\n\tmso-pattern:black none;}\r\n.xl79\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0\\.00_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\.00\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#CAEDFB;\r\n\tmso-pattern:black none;}\r\n.xl80\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022Medium Date\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#CAEDFB;\r\n\tmso-pattern:black none;}\r\n.xl81\r\n\t{font-size:10.0pt;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#CAEDFB;\r\n\tmso-pattern:black none;}\r\n.xl82\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#FBE2D5;\r\n\tmso-pattern:black none;}\r\n.xl83\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022_\\(* \\#\\,\\#\\#0\\.00_\\)\\;_\\(* \\\\\\(\\#\\,\\#\\#0\\.00\\\\\\)\\;_\\(* \\0022-\\0022??_\\)\\;_\\(\\@_\\)\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#FBE2D5;\r\n\tmso-pattern:black none;}\r\n.xl84\r\n\t{font-size:10.0pt;\r\n\tmso-number-format:\u0022Medium Date\u0022;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#FBE2D5;\r\n\tmso-pattern:black none;}\r\n.xl85\r\n\t{font-size:10.0pt;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#FBE2D5;\r\n\tmso-pattern:black none;}\r\n--\u003E\r\n\u003C/style\u003E\r\n\u003C/head\u003E\r\n\r\n\u003Cbody link=\u0022#467886\u0022 vlink=\u0022#96607D\u0022\u003E\r\n\r\n\u003Ctable border=0 cellpadding=0 cellspacing=0 width=646 style=\u0027border-collapse:\r\n collapse;width:486pt\u0027\u003E\r\n\u003C!--StartFragment--\u003E\r\n \u003Ccol width=63 style=\u0027mso-width-source:userset;mso-width-alt:2026;width:48pt\u0027\u003E\r\n \u003Ccol width=117 style=\u0027mso-width-source:userset;mso-width-alt:3733;width:88pt\u0027\u003E\r\n \u003Ccol width=91 style=\u0027mso-width-source:userset;mso-width-alt:2922;width:69pt\u0027\u003E\r\n \u003Ccol width=375 style=\u0027mso-width-source:userset;mso-width-alt:11989;width:281pt\u0027\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl67 width=63 style=\u0027height:13.0pt;width:48pt\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u003C/span\u003EMonths\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u003C/span\u003E\u003C/td\u003E\r\n  \u003Ctd class=xl68 width=117 style=\u0027border-left:none;width:88pt\u0027\u003EDate\u003C/td\u003E\r\n  \u003Ctd class=xl66 width=91 style=\u0027border-left:none;width:69pt\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u003C/span\u003EAmount\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u003C/span\u003E\u003C/td\u003E\r\n  \u003Ctd class=xl69 width=375 style=\u0027border-left:none;width:281pt\u0027\u003ERemarks\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl83 style=\u0027height:13.0pt;border-top:none\u0027\u003E\u0026nbsp;\u003C/td\u003E\r\n  \u003Ctd class=xl84 align=right style=\u0027border-top:none;border-left:none\u0027\u003E03-Jan-19\u003C/td\u003E\r\n  \u003Ctd class=xl82 style=\u0027border-top:none;border-left:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E11,11,111 \u003C/td\u003E\r\n  \u003Ctd class=xl85 style=\u0027border-top:none;border-left:none\u0027\u003EMoney Given\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl83 style=\u0027height:13.0pt;border-top:none\u0027\u003E\u0026nbsp;\u003C/td\u003E\r\n  \u003Ctd class=xl84 align=right style=\u0027border-top:none;border-left:none\u0027\u003E02-May-19\u003C/td\u003E\r\n  \u003Ctd class=xl82 style=\u0027border-top:none;border-left:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E22,22,222 \u003C/td\u003E\r\n  \u003Ctd class=xl85 style=\u0027border-top:none;border-left:none\u0027\u003EMoney Given\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl79 style=\u0027height:13.0pt;border-top:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E17.57 \u003C/td\u003E\r\n  \u003Ctd class=xl80 align=right style=\u0027border-top:none;border-left:none\u0027\u003E13-Jun-20\u003C/td\u003E\r\n  \u003Ctd class=xl74 style=\u0027border-top:none;border-left:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E33,33,333 \u003C/td\u003E\r\n  \u003Ctd class=xl81 style=\u0027border-top:none;border-left:none\u0027\u003EInterest @1.4%\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0 \u003C/span\u003Etill 13 June 20\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl79 style=\u0027height:13.0pt;border-top:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E13.60 \u003C/td\u003E\r\n  \u003Ctd class=xl80 align=right style=\u0027border-top:none;border-left:none\u0027\u003E13-Jun-20\u003C/td\u003E\r\n  \u003Ctd class=xl74 style=\u0027border-top:none;border-left:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E44,44,444 \u003C/td\u003E\r\n  \u003Ctd class=xl81 style=\u0027border-top:none;border-left:none\u0027\u003EInterest @1.4%\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0 \u003C/span\u003Etill 13 June 20\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl76 style=\u0027height:13.0pt;border-top:none\u0027\u003E\u0026nbsp;\u003C/td\u003E\r\n  \u003Ctd class=xl77 align=right style=\u0027border-top:none;border-left:none\u0027\u003E13-Jun-20\u003C/td\u003E\r\n  \u003Ctd class=xl75 style=\u0027border-top:none;border-left:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E55,55,555 \u003C/td\u003E\r\n  \u003Ctd class=xl78 style=\u0027border-top:none;border-left:none\u0027\u003EBalance as on 13 June\r\n  20\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl71 style=\u0027height:13.0pt;border-top:none\u0027\u003E\u0026nbsp;\u003C/td\u003E\r\n  \u003Ctd class=xl72 align=right style=\u0027border-top:none;border-left:none\u0027\u003E13-Jun-20\u003C/td\u003E\r\n  \u003Ctd class=xl70 style=\u0027border-top:none;border-left:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E(66,66,666)\u003C/td\u003E\r\n  \u003Ctd class=xl73 style=\u0027border-top:none;border-left:none\u0027\u003EMoney received on 13\r\n  June 20\u003C/td\u003E\r\n \u003C/tr\u003E\r\n \u003Ctr height=17 style=\u0027height:13.0pt\u0027\u003E\r\n  \u003Ctd height=17 class=xl71 style=\u0027height:13.0pt;border-top:none\u0027\u003E\u0026nbsp;\u003C/td\u003E\r\n  \u003Ctd class=xl72 align=right style=\u0027border-top:none;border-left:none\u0027\u003E13-Jun-20\u003C/td\u003E\r\n  \u003Ctd class=xl70 style=\u0027border-top:none;border-left:none\u0027\u003E\u003Cspan\r\n  style=\u0027mso-spacerun:yes\u0027\u003E\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0\u00A0 \u003C/span\u003E(77,77,777)\u003C/td\u003E\r\n  \u003Ctd class=xl73 style=\u0027border-top:none;border-left:none\u0027\u003EMoney received on 13\r\n  June 20\u003C/td\u003E\r\n \u003C/tr\u003E\r\n\u003C!--EndFragment--\u003E\r\n\u003C/table\u003E\r\n\r\n\u003C/body\u003E\r\n\r\n\u003C/html\u003E\r",
    text: " Months \tDate\t Amount \tRemarks\r\n\t03-Jan-19\t 11,11,111 \tMoney Given\r\n\t02-May-19\t 22,22,222 \tMoney Given\r\n 17.57 \t13-Jun-20\t 33,33,333 \tInterest @1.4%  till 13 June 20\r\n 13.60 \t13-Jun-20\t 44,44,444 \tInterest @1.4%  till 13 June 20\r\n\t13-Jun-20\t 55,55,555 \tBalance as on 13 June 20\r\n\t13-Jun-20\t (66,66,666)\tMoney received on 13 June 20\r\n\t13-Jun-20\t (77,77,777)\tMoney received on 13 June 20\r\n"
  },
  {
    item: {
      id: 59,
      kind: 'text',
      app: 'EXCEL',
      title: 'Book2 capture 59',
      time: '2026-11-28T16:33:44.144',
      pinned: false,
      tabId: null,
      text: "101\t102\r\n201\t202\r\n301\t302\r\n401\t402\r\n",
      hasImage: false,
      hasHtml: true,
      hasRtf: true,
      formats: ["Biff12","Biff8","HTML Format","UnicodeText","Rich Text Format"],
      tags: ['spreadsheet'],
      truncated: false,
      remainingChars: 0,
      sizeBytes: 36
    },
    html: "Version:1.0\r\nStartHTML:0000000105\r\nEndHTML:0000002405\r\nStartFragment:0000001705\r\nEndFragment:0000002353\r\n\r\n<html xmlns:v=\"urn:schemas-microsoft-com:vml\"\r\nxmlns:o=\"urn:schemas-microsoft-com:office:office\"\r\nxmlns:x=\"urn:schemas-microsoft-com:office:excel\"\r\nxmlns=\"http://www.w3.org/TR/REC-html40\">\r\n\r\n<head>\r\n<meta http-equiv=Content-Type content=\"text/html; charset=utf-8\">\r\n<meta name=ProgId content=Excel.Sheet>\r\n<meta name=Generator content=\"Microsoft Excel 15\">\r\n<link id=Main-File rel=Main-File\r\nhref=\"file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip.htm\">\r\n<link rel=File-List\r\nhref=\"file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip_filelist.xml\">\r\n<style>\r\n<!--table\r\n\t{mso-displayed-decimal-separator:\"\\.\";\r\n\tmso-displayed-thousand-separator:\"\\,\";}\r\n@page\r\n\t{margin:.75in .7in .75in .7in;\r\n\tmso-header-margin:.3in;\r\n\tmso-footer-margin:.3in;}\r\ntr\r\n\t{mso-height-source:auto;}\r\ncol\r\n\t{mso-width-source:auto;}\r\nbr\r\n\t{mso-data-placement:same-cell;}\r\ntd\r\n\t{padding-top:1px;\r\n\tpadding-right:1px;\r\n\tpadding-left:1px;\r\n\tmso-ignore:padding;\r\n\tcolor:black;\r\n\tfont-size:11.0pt;\r\n\tfont-weight:400;\r\n\tfont-style:normal;\r\n\ttext-decoration:none;\r\n\tfont-family:\"Aptos Narrow\", sans-serif;\r\n\tmso-font-charset:0;\r\n\tmso-number-format:General;\r\n\ttext-align:general;\r\n\tvertical-align:bottom;\r\n\tborder:none;\r\n\tmso-background-source:auto;\r\n\tmso-pattern:auto;\r\n\tmso-protection:locked visible;\r\n\twhite-space:nowrap;\r\n\tmso-rotate:0;}\r\n.xl67\r\n\t{font-weight:700;\r\n\tbackground:red;\r\n\tmso-pattern:black none;}\r\n-->\r\n</style>\r\n</head>\r\n\r\n<body link=\"#467886\" vlink=\"#96607D\">\r\n\r\n<table border=0 cellpadding=0 cellspacing=0 width=128 style='border-collapse:\r\n collapse;width:96pt'>\r\n<!--StartFragment-->\r\n <col width=64 span=2 style='width:48pt'>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl67 align=right width=64 style='height:14.5pt;\r\n  width:48pt'>101</td>\r\n  <td align=right width=64 style='width:48pt'>102</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right style='height:14.5pt'>201</td>\r\n  <td align=right>202</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right style='height:14.5pt'>301</td>\r\n  <td align=right>302</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right style='height:14.5pt'>401</td>\r\n  <td align=right>402</td>\r\n </tr>\r\n<!--EndFragment-->\r\n</table>\r\n\r\n</body>\r\n\r\n</html>\r",
    text: "101\t102\r\n201\t202\r\n301\t302\r\n401\t402\r\n"
  },
  {
    item: {
      id: 57,
      kind: 'text',
      app: 'EXCEL',
      title: 'Book2 capture 57',
      time: '2026-11-28T15:57:40.989',
      pinned: false,
      tabId: null,
      text: "1004\t1005\t1006\t1007\r\n1104\t1105\t1106\t1107\r\n1204\t1205\t1206\t1207\r\n1304\t1305\t1306\t1307\r\n1404\t1405\t1406\t1407\r\n",
      hasImage: false,
      hasHtml: true,
      hasRtf: true,
      formats: ["Biff12","Biff8","HTML Format","UnicodeText","Rich Text Format"],
      tags: ['spreadsheet'],
      truncated: false,
      remainingChars: 0,
      sizeBytes: 105
    },
    html: "Version:1.0\r\nStartHTML:0000000105\r\nEndHTML:0000002810\r\nStartFragment:0000001634\r\nEndFragment:0000002758\r\n\r\n<html xmlns:v=\"urn:schemas-microsoft-com:vml\"\r\nxmlns:o=\"urn:schemas-microsoft-com:office:office\"\r\nxmlns:x=\"urn:schemas-microsoft-com:office:excel\"\r\nxmlns=\"http://www.w3.org/TR/REC-html40\">\r\n\r\n<head>\r\n<meta http-equiv=Content-Type content=\"text/html; charset=utf-8\">\r\n<meta name=ProgId content=Excel.Sheet>\r\n<meta name=Generator content=\"Microsoft Excel 15\">\r\n<link id=Main-File rel=Main-File\r\nhref=\"file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip.htm\">\r\n<link rel=File-List\r\nhref=\"file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip_filelist.xml\">\r\n<style>\r\n<!--table\r\n\t{mso-displayed-decimal-separator:\"\\.\";\r\n\tmso-displayed-thousand-separator:\"\\,\";}\r\n@page\r\n\t{margin:.75in .7in .75in .7in;\r\n\tmso-header-margin:.3in;\r\n\tmso-footer-margin:.3in;}\r\ntr\r\n\t{mso-height-source:auto;}\r\ncol\r\n\t{mso-width-source:auto;}\r\nbr\r\n\t{mso-data-placement:same-cell;}\r\ntd\r\n\t{padding-top:1px;\r\n\tpadding-right:1px;\r\n\tpadding-left:1px;\r\n\tmso-ignore:padding;\r\n\tcolor:black;\r\n\tfont-size:11.0pt;\r\n\tfont-weight:400;\r\n\tfont-style:normal;\r\n\ttext-decoration:none;\r\n\tfont-family:\"Aptos Narrow\", sans-serif;\r\n\tmso-font-charset:0;\r\n\tmso-number-format:General;\r\n\ttext-align:general;\r\n\tvertical-align:bottom;\r\n\tborder:none;\r\n\tmso-background-source:auto;\r\n\tmso-pattern:auto;\r\n\tmso-protection:locked visible;\r\n\twhite-space:nowrap;\r\n\tmso-rotate:0;}\r\n-->\r\n</style>\r\n</head>\r\n\r\n<body link=\"#467886\" vlink=\"#96607D\">\r\n\r\n<table border=0 cellpadding=0 cellspacing=0 width=256 style='border-collapse:\r\n collapse;width:192pt'>\r\n<!--StartFragment-->\r\n <col width=64 span=4 style='width:48pt'>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right width=64 style='height:14.5pt;width:48pt'>1004</td>\r\n  <td align=right width=64 style='width:48pt'>1005</td>\r\n  <td align=right width=64 style='width:48pt'>1006</td>\r\n  <td align=right width=64 style='width:48pt'>1007</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right style='height:14.5pt'>1104</td>\r\n  <td align=right>1105</td>\r\n  <td align=right>1106</td>\r\n  <td align=right>1107</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right style='height:14.5pt'>1204</td>\r\n  <td align=right>1205</td>\r\n  <td align=right>1206</td>\r\n  <td align=right>1207</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right style='height:14.5pt'>1304</td>\r\n  <td align=right>1305</td>\r\n  <td align=right>1306</td>\r\n  <td align=right>1307</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 align=right style='height:14.5pt'>1404</td>\r\n  <td align=right>1405</td>\r\n  <td align=right>1406</td>\r\n  <td align=right>1407</td>\r\n </tr>\r\n<!--EndFragment-->\r\n</table>\r\n\r\n</body>\r\n\r\n</html>\r",
    text: "1004\t1005\t1006\t1007\r\n1104\t1105\t1106\t1107\r\n1204\t1205\t1206\t1207\r\n1304\t1305\t1306\t1307\r\n1404\t1405\t1406\t1407\r\n"
  },
  {
    item: {
      id: 52,
      kind: 'text',
      app: 'EXCEL',
      title: 'Book2 capture 52',
      time: '2026-11-28T11:55:45.828',
      pinned: false,
      tabId: null,
      text: "Remarks\r\nMoney Given\r\nMoney Given\r\nInterest @1.4%  till 13 June 20\r\nInterest @1.4%  till 13 June 20\r\nBalance as on 13 June 20\r\nMoney received on 13 June 20\r\nMoney received on 13 June 20\r\n",
      hasImage: false,
      hasHtml: true,
      hasRtf: true,
      formats: ["Biff12","Biff8","HTML Format","UnicodeText","Rich Text Format"],
      tags: ['spreadsheet'],
      truncated: false,
      remainingChars: 0,
      sizeBytes: 187
    },
    html: "Version:1.0\r\nStartHTML:0000000105\r\nEndHTML:0000004129\r\nStartFragment:0000002819\r\nEndFragment:0000004077\r\n\r\n<html xmlns:v=\"urn:schemas-microsoft-com:vml\"\r\nxmlns:o=\"urn:schemas-microsoft-com:office:office\"\r\nxmlns:x=\"urn:schemas-microsoft-com:office:excel\"\r\nxmlns=\"http://www.w3.org/TR/REC-html40\">\r\n\r\n<head>\r\n<meta http-equiv=Content-Type content=\"text/html; charset=utf-8\">\r\n<meta name=ProgId content=Excel.Sheet>\r\n<meta name=Generator content=\"Microsoft Excel 15\">\r\n<link id=Main-File rel=Main-File\r\nhref=\"file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip.htm\">\r\n<link rel=File-List\r\nhref=\"file:///C:/Users/You/AppData/Local/Temp/msohtmlclip1/01/clip_filelist.xml\">\r\n<style>\r\n<!--table\r\n\t{mso-displayed-decimal-separator:\"\\.\";\r\n\tmso-displayed-thousand-separator:\"\\,\";}\r\n@page\r\n\t{margin:.75in .7in .75in .7in;\r\n\tmso-header-margin:.3in;\r\n\tmso-footer-margin:.3in;}\r\ntr\r\n\t{mso-height-source:auto;}\r\ncol\r\n\t{mso-width-source:auto;}\r\nbr\r\n\t{mso-data-placement:same-cell;}\r\ntd\r\n\t{padding-top:1px;\r\n\tpadding-right:1px;\r\n\tpadding-left:1px;\r\n\tmso-ignore:padding;\r\n\tcolor:black;\r\n\tfont-size:11.0pt;\r\n\tfont-weight:400;\r\n\tfont-style:normal;\r\n\ttext-decoration:none;\r\n\tfont-family:\"Aptos Narrow\", sans-serif;\r\n\tmso-font-charset:0;\r\n\tmso-number-format:General;\r\n\ttext-align:general;\r\n\tvertical-align:bottom;\r\n\tborder:none;\r\n\tmso-background-source:auto;\r\n\tmso-pattern:auto;\r\n\tmso-protection:locked visible;\r\n\twhite-space:nowrap;\r\n\tmso-rotate:0;}\r\n.xl67\r\n\t{font-size:10.0pt;\r\n\tfont-weight:700;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\ttext-align:center;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#D9D9D9;\r\n\tmso-pattern:black none;}\r\n.xl68\r\n\t{font-size:10.0pt;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;}\r\n.xl69\r\n\t{font-size:10.0pt;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#DAF2D0;\r\n\tmso-pattern:black none;}\r\n.xl70\r\n\t{font-size:10.0pt;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#CAEDFB;\r\n\tmso-pattern:black none;}\r\n.xl71\r\n\t{font-size:10.0pt;\r\n\tfont-family:Aptos, sans-serif;\r\n\tmso-font-charset:0;\r\n\tvertical-align:middle;\r\n\tborder:.5pt solid windowtext;\r\n\tbackground:#FBE2D5;\r\n\tmso-pattern:black none;}\r\n-->\r\n</style>\r\n</head>\r\n\r\n<!--comp--><!--for--><!--it--><!--comp--><!--for--><!--it--><!--comp--><!--for--><!--it--><!--if--><!--/it--><!--/for--><!--/comp--><!--/if--><!--/it--><!--/for--><!--/comp--><!--/it--><!--it--><!--if--><!--/if--><!--/it--><!--/for--><!--/comp-->\r\n\r\n<body link=\"#467886\" vlink=\"#96607D\">\r\n\r\n<table border=0 cellpadding=0 cellspacing=0 width=64 style='border-collapse:\r\n collapse;width:48pt'>\r\n<!--StartFragment-->\r\n <col width=64 style='width:48pt'>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl67 width=64 style='height:14.5pt;width:48pt'>Remarks</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl71 style='height:14.5pt;border-top:none'>Money Given</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl71 style='height:14.5pt;border-top:none'>Money Given</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl70 style='height:14.5pt;border-top:none'>Interest\r\n  @1.4%<span style='mso-spacerun:yes'>  </span>till 13 June 20</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl70 style='height:14.5pt;border-top:none'>Interest\r\n  @1.4%<span style='mso-spacerun:yes'>  </span>till 13 June 20</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl69 style='height:14.5pt;border-top:none'>Balance as on\r\n  13 June 20</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl68 style='height:14.5pt;border-top:none'>Money received\r\n  on 13 June 20</td>\r\n </tr>\r\n <tr height=19 style='height:14.5pt'>\r\n  <td height=19 class=xl68 style='height:14.5pt;border-top:none'>Money received\r\n  on 13 June 20</td>\r\n </tr>\r\n<!--EndFragment-->\r\n</table>\r\n\r\n</body>\r\n\r\n</html>\r",
    text: "Remarks\r\nMoney Given\r\nMoney Given\r\nInterest @1.4%  till 13 June 20\r\nInterest @1.4%  till 13 June 20\r\nBalance as on 13 June 20\r\nMoney received on 13 June 20\r\nMoney received on 13 June 20\r\n"
  },
  // An Alt+Enter header: Excel writes the in-cell line break as <br>, and the text plane quotes the
  // cell because it holds a line break. A save must keep both halves in ONE cell.
  {
    item: {
      id: 62,
      kind: 'text',
      app: 'EXCEL',
      title: 'Excel capture 62 — Alt+Enter in a cell',
      time: '2026-11-28T17:05:00.000',
      pinned: false,
      tabId: null,
      text: '\"Additions 1st Half\n(upto 03/10)\"\tAmount\r\nJanuary\t1,200\r\nFebruary\t900\r\n',
      hasImage: false,
      hasHtml: true,
      hasRtf: true,
      formats: ['Biff12', 'Biff8', 'HTML Format', 'UnicodeText', 'Rich Text Format'],
      tags: ['spreadsheet'],
      truncated: false,
      remainingChars: 0,
      sizeBytes: 132
    },
    html:
      "<table border=0 cellpadding=0 cellspacing=0>\r\n" +
      " <tr height=19 style='height:14.5pt'>\r\n" +
      "  <td height=19 style='height:14.5pt'>Additions 1st Half<br>(upto 03/10)</td>\r\n" +
      "  <td>Amount</td>\r\n" +
      " </tr>\r\n" +
      " <tr height=19 style='height:14.5pt'>\r\n" +
      "  <td height=19 style='height:14.5pt'>January</td>\r\n" +
      "  <td align=right>1,200</td>\r\n" +
      " </tr>\r\n" +
      " <tr height=19 style='height:14.5pt'>\r\n" +
      "  <td height=19 style='height:14.5pt'>February</td>\r\n" +
      "  <td align=right>900</td>\r\n" +
      " </tr>\r\n" +
      "</table>\r\n",
    text: '\"Additions 1st Half\n(upto 03/10)\"\tAmount\r\nJanuary\t1,200\r\nFebruary\t900\r\n'
  },
  // Merged cells: colspan=2 on the header and rowspan=2 on the body. The occupancy grid must keep
  // every later value in its own column, with only empty fields under the covered slots.
  {
    item: {
      id: 63,
      kind: 'text',
      app: 'EXCEL',
      title: 'Excel capture 63 — merged cells',
      time: '2026-11-28T17:06:00.000',
      pinned: false,
      tabId: null,
      text: 'Merged Header\t\tC3\r\nSpan2\tB2\tC2\r\n\tB3\tC3b\r\nA4\tB4\tC4\r\n',
      hasImage: false,
      hasHtml: true,
      hasRtf: true,
      formats: ['Biff12', 'Biff8', 'HTML Format', 'UnicodeText', 'Rich Text Format'],
      tags: ['spreadsheet'],
      truncated: false,
      remainingChars: 0,
      sizeBytes: 96
    },
    html:
      "<table border=0 cellpadding=0 cellspacing=0>\r\n" +
      " <tr height=19 style='height:14.5pt'>\r\n" +
      "  <td height=19 colspan=2 style='height:14.5pt'>Merged Header</td>\r\n" +
      "  <td>C3</td>\r\n" +
      " </tr>\r\n" +
      " <tr height=19 style='height:14.5pt'>\r\n" +
      "  <td height=19 rowspan=2 style='height:14.5pt'>Span2</td>\r\n" +
      "  <td>B2</td>\r\n" +
      "  <td>C2</td>\r\n" +
      " </tr>\r\n" +
      " <tr height=19 style='height:14.5pt'>\r\n" +
      "  <td>B3</td>\r\n" +
      "  <td>C3b</td>\r\n" +
      " </tr>\r\n" +
      " <tr height=19 style='height:14.5pt'>\r\n" +
      "  <td>A4</td>\r\n" +
      "  <td>B4</td>\r\n" +
      "  <td>C4</td>\r\n" +
      " </tr>\r\n" +
      "</table>\r\n",
    text: 'Merged Header\t\tC3\r\nSpan2\tB2\tC2\r\n\tB3\tC3b\r\nA4\tB4\tC4\r\n'
  },
]
