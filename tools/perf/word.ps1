# Word side of the paste test: talks to the ALREADY OPEN Word document named by -Doc (default Document1)
# through COM. Never opens, saves or closes a document.
#   word.ps1 hwnd              -> Word window handle of that document (paste target)
#   word.ps1 clear             -> empties the document body
#   word.ps1 stats [-Text f]   -> JSON: chars, tables, first table rows/cols, pictures; -Text writes the body text to f
param([Parameter(Mandatory)][string]$Op, [string]$Doc = 'Document1', [string]$Text)
$ErrorActionPreference = 'Stop'
$word = [Runtime.InteropServices.Marshal]::GetActiveObject('Word.Application')
$d = $null
foreach ($x in $word.Documents) { if ($x.Name -eq $Doc) { $d = $x } }
if (-not $d) { throw "Word document '$Doc' is not open" }
switch ($Op) {
    'hwnd' { $d.ActiveWindow.Hwnd }
    'clear' { $d.Content.Delete() | Out-Null; 'ok' }
    'stats' {
        $t = $d.Tables
        $r = [ordered]@{
            chars = $d.Content.Characters.Count
            tables = $t.Count
            rows = if ($t.Count) { $t.Item(1).Rows.Count } else { 0 }
            cols = if ($t.Count) { $t.Item(1).Columns.Count } else { 0 }
            pictures = $d.InlineShapes.Count + $d.Shapes.Count
        }
        if ($Text) { [IO.File]::WriteAllText($Text, $d.Content.Text, (New-Object Text.UTF8Encoding $false)) }
        $r | ConvertTo-Json -Compress
    }
    default { throw "unknown op $Op" }
}
