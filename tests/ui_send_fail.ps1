# Send voi claude GIA (exe thoat ma 1, stderr "X"): dong do phai chua "X" va chip tep phai quay lai hang cho, N/N lan.
# Khong chay claude that, khong chay server.py, khong cham AutoCAD. Can tests\build-test.cmd truoc (tao ClaudePalette.dll).
#   powershell -NoProfile -STA -File tests\ui_send_fail.ps1 [-N 20]
param(
  [string]$Dll = "$env:TEMP\cad-mcp-test\ClaudePalette.dll",
  [string]$Fx = "$env:TEMP\cad-mcp-test\fixtures",
  [int]$N = 20
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
[AppDomain]::CurrentDomain.add_AssemblyResolve({
  param($sender, $e)
  $f = 'C:\Program Files\Autodesk\AutoCAD 2022\' + ($e.Name -split ',')[0] + '.dll'
  if (Test-Path $f) { [Reflection.Assembly]::LoadFrom($f) }
})
$stub = Join-Path ([IO.Path]::GetTempPath()) 'cad-mcp-fake-claude.exe'
Remove-Item $stub -ErrorAction SilentlyContinue
Add-Type -TypeDefinition 'public static class FakeClaude { public static int Main() { System.Console.Error.WriteLine("X"); return 1; } }' -OutputType ConsoleApplication -OutputAssembly $stub
# Ghim Provider=claude: KHONG doc/ghi HKCU\Software\ClaudeCad that (user co the dang chon Codex/Gemini). Hook TRUOC khi tao ClaudeUi (mau ui_send_fail_ai.ps1)
$asm0 = [Reflection.Assembly]::LoadFrom($Dll)
$tmp0 = Join-Path ([IO.Path]::GetTempPath()) ('cad-mcp-uisf-' + [guid]::NewGuid().ToString('N'))
$home0 = Join-Path $tmp0 'home'; New-Item -ItemType Directory -Force $home0 | Out-Null
@{ mcpServers = @{ autocad = @{ command = 'python'; args = @('server.py') } } } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $home0 'mcp.json')
$rk0 = 'Software\ClaudeCad-UiTest-' + [guid]::NewGuid().ToString('N')
$h0 = $asm0.GetType('ClaudeCad.TestHooks', $true); $h0.GetField('RegKey').SetValue($null, $rk0); $h0.GetField('Home').SetValue($null, $home0)
$k0 = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($rk0); $k0.SetValue('Provider', 'claude'); $k0.Close()
$t = [Reflection.Assembly]::LoadFrom($Dll).GetType('ClaudeCad.ClaudeUi', $true)
$bf = [Reflection.BindingFlags]'Instance,Static,NonPublic,Public'
$t.GetField('ExeOverride', $bf).SetValue($null, $stub)
$ui = [Activator]::CreateInstance($t)
function F($name) { $t.GetField($name, $bf).GetValue($ui) }
function M($name, [object[]]$a) {
  $b = New-Object object[] $a.Length
  for ($i = 0; $i -lt $a.Length; $i++) { if ($null -ne $a[$i]) { $b[$i] = $a[$i].psobject.BaseObject } }
  $t.GetMethod($name, $bf).Invoke($ui, $b)
}
function Pump {
  $f = New-Object Windows.Threading.DispatcherFrame
  [Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::Background, [Action]{ $f.Continue = $false }) | Out-Null
  [Windows.Threading.Dispatcher]::PushFrame($f)
}
function WaitFor([scriptblock]$cond, [int]$sec) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  do { Pump; Start-Sleep -Milliseconds 30 } while (-not (& $cond) -and $sw.Elapsed.TotalSeconds -lt $sec)
  Pump
}
$ok = 0
try {
  $pv = $t.GetMethod('ProviderValue', $bf).Invoke($null, @())
  if ($pv -ne 'claude') { throw "ProviderValue() = $pv, phai la claude" }
  'ProviderValue() == claude (key rieng): PASS'
  for ($i = 1; $i -le $N; $i++) {
    M 'AddFiles' @(, [string[]]@("$Fx\big.txt"))
    WaitFor { (F 'loading').Count -eq 0 } 30
    $before = (F 'pending').Count
    M 'Send' @('hello')
    WaitFor { $null -eq (F 'turn') -and (F 'log').Children.Count -gt 0 -and @((F 'log').Children | Where-Object { $_ -is [Windows.Controls.TextBox] -and $_.Text -like 'L*: X' }).Count -gt 0 } 30
    $red = @((F 'log').Children | Where-Object { $_ -is [Windows.Controls.TextBox] -and $_.Text -like 'L*: X' }).Count
    $chip = (F 'pending').Count
    if ($before -eq 1 -and $red -eq 1 -and $chip -eq 1 -and $null -eq (F 'turn')) { $ok++ } else { "FAIL lan ${i}: pending truoc=$before red=$red pending sau=$chip" }
    (F 'log').Children.Clear()
    $items = @(F 'pending'); foreach ($a in $items) { M 'RemoveAttachment' @($a) }
  }
  # ---- K9 (spec-skills-shared 11.4): claude gia thu hai (tests\ai-stub\FakeClaude.cs) doc --append-system-prompt va ghi SKILLSHA / SKILLENV; phai khop SkillState.Text cua C# ----
  $fk = Join-Path ([IO.Path]::GetTempPath()) 'cad-mcp-fake-claude-k9.exe'
  Remove-Item $fk -ErrorAction SilentlyContinue
  Add-Type -TypeDefinition (Get-Content -Raw (Join-Path $PSScriptRoot 'ai-stub\FakeClaude.cs')) -OutputType ConsoleApplication -OutputAssembly $fk -ReferencedAssemblies System.dll
  $klog = Join-Path $tmp0 'fake-claude.log'
  $env:FAKE_LOG = $klog; $env:FAKE_PIDFILE = Join-Path $tmp0 'k.pids'
  $sd = Join-Path $home0 '.claude\skills\a'; New-Item -ItemType Directory -Force $sd | Out-Null
  [IO.File]::WriteAllText("$sd\SKILL.md", "---`nname: a`ndescription: Mo ta a`n---`nNoi dung.`n", (New-Object Text.UTF8Encoding $false))
  $att0 = $asm0.GetType('ClaudeCad.Attach', $true)
  $S0 = $att0.GetMethod('ScanSkills', [Type[]]@([string])).Invoke($null, [object[]]@([string]$home0))
  $bm = [regex]::Match($S0.Text, '<skill_index_[^>]*>[\s\S]*?</skill_index_[^>]*>')
  $sha = [Security.Cryptography.SHA256]::Create()
  $want = if ($bm.Success) { (-join ($sha.ComputeHash((New-Object Text.UTF8Encoding $false).GetBytes($bm.Value)) | ForEach-Object { $_.ToString('x2') })).Substring(0, 8) } else { 'none' }
  $t.GetField('ExeOverride', $bf).SetValue($null, $fk)
  M 'KillLive' @(); (F 'log').Children.Clear()
  M 'Send' @('k9'); WaitFor { $null -eq (F 'turn') } 30
  $kl = @(Get-Content $klog -ErrorAction SilentlyContinue)
  if ($bm.Success -and ($kl -contains "SKILLSHA|$want") -and ($kl -contains 'SKILLENV|a')) { 'claude gia: SKILLSHA = SHA cua S.Text (C#), SKILLENV=a: PASS' } else { "claude gia FAIL: want=$want log=$($kl -join ' ; ')"; $ok = -1 }
  M 'KillLive' @(); Remove-Item $fk -ErrorAction SilentlyContinue
  # ---- tien trinh am: claude gia doc stdin, tra result, giu song; 2 lan Gui phai chay tren CUNG 1 tien trinh (khong session id -> khong dung SessionFile that) ----
  $echo = Join-Path ([IO.Path]::GetTempPath()) 'cad-mcp-fake-claude-echo.exe'
  $pidf = Join-Path ([IO.Path]::GetTempPath()) 'cad-mcp-fake-claude-echo.pids'
  Remove-Item $echo, $pidf -ErrorAction SilentlyContinue
  $env:FAKE_PIDFILE = $pidf
  Add-Type -TypeDefinition 'public static class EchoClaude { public static int Main() { string l; var pf = System.Environment.GetEnvironmentVariable("FAKE_PIDFILE"); while ((l = System.Console.In.ReadLine()) != null) { System.IO.File.AppendAllText(pf, System.Diagnostics.Process.GetCurrentProcess().Id + System.Environment.NewLine); System.Console.Out.WriteLine("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}}"); System.Console.Out.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\",\"duration_ms\":1,\"duration_api_ms\":1,\"num_turns\":1,\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}"); System.Console.Out.Flush(); } return 0; } }' -OutputType ConsoleApplication -OutputAssembly $echo
  $t.GetField('ExeOverride', $bf).SetValue($null, $echo)
  (F 'log').Children.Clear()
  M 'Send' @('mot'); WaitFor { $null -eq (F 'turn') } 30
  M 'Send' @('hai'); WaitFor { $null -eq (F 'turn') } 30
  $pids = @(Get-Content $pidf -ErrorAction SilentlyContinue)
  $live = $t.GetField('live', $bf).GetValue($ui)
  if ($pids.Count -eq 2 -and $pids[0] -eq $pids[1] -and $null -ne $live) { 'warm: 2 tin nhan, cung 1 tien trinh, van song: PASS' } else { "warm FAIL: pids=$($pids -join ',') live=$($null -ne $live)"; $ok = -1 }
  $wp = Get-Process -Id ([int]$pids[0]) -ErrorAction SilentlyContinue
  M 'Shutdown' @()
  Start-Sleep -Milliseconds 500
  if ($pids.Count -gt 0 -and (Get-Process -Id ([int]$pids[0]) -ErrorAction SilentlyContinue)) { 'warm FAIL: Shutdown khong kill tien trinh'; $ok = -1 }
  Remove-Item $echo, $pidf -ErrorAction SilentlyContinue
} finally {
  M 'Shutdown' @()
  Remove-Item $stub -ErrorAction SilentlyContinue
  try { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($rk0, $false) } catch { }
  Remove-Item -Recurse -Force $tmp0 -ErrorAction SilentlyContinue
}
"$ok/$N PASS"
if ($ok -ne $N) { exit 1 }
