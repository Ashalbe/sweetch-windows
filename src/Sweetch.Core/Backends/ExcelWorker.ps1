$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ExcelWindowProcess {
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
'@

$existing = @(Get-Process -Name EXCEL -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
$excel = $null
$books = $null
$book = $null
$owned = $false
$exitCode = 0
try {
    $excel = New-Object -ComObject Excel.Application
    [uint32]$excelProcessId = 0
    [void][ExcelWindowProcess]::GetWindowThreadProcessId([IntPtr]$excel.Hwnd, [ref]$excelProcessId)
    if ($excelProcessId -eq 0 -or $existing -contains [int]$excelProcessId) {
        throw 'Excel did not provide a separate process; existing workbooks were left untouched.'
    }
    $owned = $true
    $startTicks = (Get-Process -Id $excelProcessId).StartTime.ToUniversalTime().Ticks
    [IO.File]::WriteAllText($env:SWEETCH_EXCEL_PIDFILE, "$excelProcessId,$startTicks")
    $excel.Visible = $false
    $excel.DisplayAlerts = $false
    $excel.EnableEvents = $false
    $excel.AskToUpdateLinks = $false
    $excel.AutomationSecurity = 3 # msoAutomationSecurityForceDisable, this instance only.
    $books = $excel.Workbooks
    $missing = [Type]::Missing
    # Read-only, no link updates/password prompts/recent-file entry. Local=false is essential:
    # OOXML formulas use invariant English names and separators even in Russian Excel.
    $book = $books.Open($env:SWEETCH_EXCEL_INPUT, 0, $true, $missing, '', '', $true,
        $missing, $missing, $false, $false, $missing, $false, $false)
    switch ($env:SWEETCH_EXCEL_FORMAT) {
        'pdf' { $book.ExportAsFixedFormat(0, $env:SWEETCH_EXCEL_OUTPUT, 0, $true, $false, $missing, $missing, $false) }
        'ods' { $book.SaveAs($env:SWEETCH_EXCEL_OUTPUT, 60) }
        'xlsx' { $book.SaveAs($env:SWEETCH_EXCEL_OUTPUT, 51) }
        default { throw 'Unsupported Excel output format.' }
    }
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    $exitCode = 1
}
finally {
    if ($null -ne $book) {
        try { $book.Close($false) } catch { }
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($book)
    }
    if ($null -ne $books) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($books) }
    if ($null -ne $excel) {
        if ($owned) { try { $excel.Quit() } catch { } }
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($excel)
    }
}
exit $exitCode
