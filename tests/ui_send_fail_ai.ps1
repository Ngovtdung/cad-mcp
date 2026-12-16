# Codex / Gemini GIA qua palette that (ClaudeUi): 2 luot + resume, ket thuc / kill + noi lai, guard cong cu (kill + dong do), ma loi (chua dang nhap / key sai / han muc),
# Dung, anh tam, key khong ro ri, model/effort theo provider, sessionProv. Mau: tests\ui_send_fail.ps1.
# KHONG chay codex/gemini that, khong mang, khong key that, khong cham AutoCAD, khong ghi registry/Home that: dung TestHooks (registry rieng + Home tam), xoa o cuoi.
# Can tests\build-test.cmd truoc (tao ClaudePalette.dll).   powershell -NoProfile -ExecutionPolicy Bypass -STA -File tests\ui_send_fail_ai.ps1
param(
  [string]$Dll = "$env:TEMP\cad-mcp-test\ClaudePalette.dll",
  [string]$Fx = "$env:TEMP\cad-mcp-test\fixtures",
  [string]$Repo = (Split-Path -Parent $PSScriptRoot),
  # Home thu nghiem nam duoi thu muc nay. Google (AgyWorkProblem, T20) chi nhin tu Work toi goc repo git (.git) gan nhat: neu $TmpBase nam trong repo git co .agents / AGENTS.md / GEMINI.md
  # thi Google bi chan dung nhu san pham -> script bao SKIP phan Google; khi do dung -TmpBase <thu muc ngoai repo>
  [string]$TmpBase = [IO.Path]::GetTempPath(),
  # -Only history: chỉ chạy phần lịch sử theo bản vẽ (3.3.2, cuối tệp); mặc định chạy tất cả
  # -Only provider-switch runs the same-DWG WPF provider selector regression.
  [string]$Only = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Drawing
[AppDomain]::CurrentDomain.add_AssemblyResolve({
  param($sender, $e)
  $f = 'C:\Program Files\Autodesk\AutoCAD 2022\' + ($e.Name -split ',')[0] + '.dll'
  if (Test-Path $f) { [Reflection.Assembly]::LoadFrom($f) }
})
$tmp = Join-Path $TmpBase ('cad-mcp-ai-' + [guid]::NewGuid().ToString('N'))
$home1 = Join-Path $tmp 'home'
New-Item -ItemType Directory -Force $home1 | Out-Null
$python = (Get-Command python -ErrorAction Stop).Source
@{ mcpServers = @{ autocad = @{ command = $python; args = @('server.py') } } } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $home1 'mcp.json')
New-Item -ItemType Directory -Force (Join-Path $home1 'python') | Out-Null
Copy-Item -LiteralPath $python -Destination (Join-Path $home1 'python/python.exe')
Copy-Item -LiteralPath (Join-Path $Repo 'AgyToolGuard.py') -Destination $home1
$log = Join-Path $tmp 'fake.log'; $pidf = Join-Path $tmp 'fake.pids'; $scen = Join-Path $tmp 'scen.txt'
$env:FAKE_LOG = $log; $env:FAKE_PIDFILE = $pidf; $env:FAKE_SCEN = $scen
$env:CAD_FAKE_LOG = $log; $env:CAD_FAKE_PIDFILE = $pidf; $env:CAD_FAKE_SCEN = $scen   # FakeAgy: env của agy dựng theo danh sách trắng (chỉ CAD_* sống sót)
# bien "doc" ma palette phai xoa truoc khi chay CLI (M2 / 5.3): dat de kiem
$env:NODE_OPTIONS = '--no-warnings'; $env:OPENAI_API_KEY = 'decoy-not-real'; $env:GEMINI_API_KEY = 'decoy-not-real'; $env:CODEX_API_KEY = 'decoy-not-real'; $env:CLOUD_CODE_URL = 'http://decoy.invalid'; $env:FOO = 'bar'
$fc = Join-Path $tmp 'fake-codex.exe'; $fg = Join-Path $tmp 'fake-agy.exe'; $fk = Join-Path $tmp 'fake-claude.exe'
Add-Type -TypeDefinition (Get-Content -Raw (Join-Path $Repo 'tests\ai-stub\FakeCodex.cs')) -OutputType ConsoleApplication -OutputAssembly $fc -ReferencedAssemblies System.dll
Add-Type -TypeDefinition (Get-Content -Raw (Join-Path $Repo 'tests\ai-stub\FakeClaude.cs')) -OutputType ConsoleApplication -OutputAssembly $fk -ReferencedAssemblies System.dll
Add-Type -TypeDefinition (Get-Content -Raw (Join-Path $Repo 'tests\ai-stub\FakeAgy.cs')) -OutputType ConsoleApplication -OutputAssembly $fg -ReferencedAssemblies System.dll
$png = Join-Path $tmp 'anh.png'
$bmp = New-Object System.Drawing.Bitmap 8, 8; $bmp.SetPixel(1, 1, [System.Drawing.Color]::Red); $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()

$asm = [Reflection.Assembly]::LoadFrom($Dll)
$rk = 'Software\ClaudeCadTest_' + [guid]::NewGuid().ToString('N')
$hooks = $asm.GetType('ClaudeCad.TestHooks', $true)
$hooks.GetField('RegKey').SetValue($null, $rk); $hooks.GetField('Home').SetValue($null, $home1)
$prov = $asm.GetType('ClaudeCad.Prov', $true)
$t = $asm.GetType('ClaudeCad.ClaudeUi', $true)
$bf = [Reflection.BindingFlags]'Instance,Static,NonPublic,Public'
$ui = $null
$n = 0; $bad = 0
function Check($label, $cond, $detail) { $script:n++; if (-not $cond) { $script:bad++; "FAIL $label" + $(if ($detail) { "`n   $detail" }) } }
function Reg($name, $v) { $k = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($rk); if ($null -eq $v) { $k.DeleteValue($name, $false) } else { $k.SetValue($name, $v) }; $k.Close() }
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
function Chat { (@((F 'log').Children | ForEach-Object { if ($_ -is [Windows.Controls.TextBox]) { $_.Text } }) -join "`n") }
function LogL { @(Get-Content $log -Encoding UTF8 -ErrorAction SilentlyContinue) }
function Pids { @(Get-Content $pidf -ErrorAction SilentlyContinue | Where-Object { $_ }) }
function Scen($s) { Set-Content $scen $s }
function Reset { Remove-Item $log, $pidf -ErrorAction SilentlyContinue; (F 'log').Children.Clear() }
function SendWait($text, [int]$sec = 30) { M 'Send' @($text); WaitFor { $null -eq (F 'turn') } $sec }
function LastPid { $m = @(LogL | Where-Object { $_ -like 'PROMPT|PID=*' }); if ($m.Count -gt 0) { ($m[-1] -split '[|=]')[2] } else { @(Pids)[-1] } }
function Dead($id) { -not (Get-Process -Id ([int]$id) -ErrorAction SilentlyContinue) }
function Provider($p, $exe) { Reg 'Provider' $p; $t.GetField('ExeOverride', $bf).SetValue($null, $exe); M 'SyncSettings' @() }
$ck = 'sk-' + ('a1B2c3D4e5' * 5)                  # key Codex GIA (khop KeyProblem)
function KeyIn($log) { $s = (Get-Content $log -Raw -ErrorAction SilentlyContinue); ($s -match [regex]::Escape($ck)) }

try {
  $ui = [Activator]::CreateInstance($t)
  Reg 'Hotkeys' $null
  if ($Only -notin 'history', 'provider-switch') {
  # ============================ CODEX ============================
  Provider 'codex' $fc
  Scen 'ok'; Reset
  SendWait 'mot'
  $L = LogL
  $args1 = ($L | Where-Object { $_ -like 'ARGS|*' } | Select-Object -First 1)
  Check 'codex luot 1: exec moi, co --json --strict-config, KHONG resume' ($args1 -like '*exec*--json*--strict-config*-C*codex-home\work* -' -and $args1 -notlike '*resume*') $args1
  Check 'codex luot 1: stdin = chu thuan co cau hoi' (($L | Where-Object { $_ -like 'STDIN|*mot*' }).Count -eq 1)
  Check 'codex env: CODEX_HOME + ghim + pid, KHONG CODEX_API_KEY/OPENAI_API_KEY/NODE_OPTIONS/RUST_LOG (xoa tu env cha)' (($L -join "`n") -match 'ENV\|CODEX_HOME=set\|CODEX_API_KEY=unset\|OPENAI_API_KEY=unset\|NODE_OPTIONS=unset\|RUST_LOG=unset\|PIN=set\|PID=set\|CWD_END=work')
  Check 'codex luot 1: chat co tool + chu tra loi, trang thai Xong' ((Chat) -like '*codex ok*' -and (F 'status').Text -like 'Xong*') ((F 'status').Text)
  Check 'codex: khong giu am (live = null sau luot)' ($null -eq $t.GetField('live', $bf).GetValue($ui))
  Check 'codex luot khong co PDF: CAD_CLAUDE_ATT_DIR KHONG duoc dat (C4)' (($L | Where-Object { $_ -like 'ATT|*' } | Select-Object -First 1) -eq 'ATT|unset')
  $thr1 = (($L | Where-Object { $_ -like 'THREAD|*' } | Select-Object -First 1) -split '\|')[1]
  SendWait 'hai'
  $L = LogL
  $a2 = @($L | Where-Object { $_ -like 'ARGS|*' })[1]
  Check 'codex luot 2: exec ... resume <thread_id> -, co co exec truoc resume' ($a2 -like "*--strict-config*-C*resume --skip-git-repo-check $thr1 -") $a2
  Check 'codex luot 2: THREAD resumed=True, 2 tien trinh khac nhau (moi luot 1 tien trinh)' (($L -join "`n") -match 'resumed=True' -and @(Pids | Select-Object -Unique).Count -eq 2)
  Check 'codex luot 2: chat co "(resume)"' ((Chat) -like '*codex ok (resume)*')
  Check 'codex: home rieng da tao + khoa ACL + config.toml dung' ((Test-Path "$home1\codex-home\config.toml") -and (Get-Content "$home1\codex-home\config.toml" -Raw) -match 'approval_policy = "never"' -and (New-Object IO.DirectoryInfo "$home1\codex-home").GetAccessControl().AreAccessRulesProtected)
  # model + effort theo provider (registry rieng)
  Reg 'Model.codex' 'gpt-6.2-sol'; Reg 'Effort.codex' 'high'; M 'SyncSettings' @(); Reset
  SendWait 'ba'
  $a3 = (LogL | Where-Object { $_ -like 'ARGS|*' } | Select-Object -First 1)
  Check 'codex model/effort: -m gpt-6.2-sol va -c model_reasoning_effort="high"' ($a3 -like '*-m gpt-6.2-sol*model_reasoning_effort="high"*') $a3
  Check 'registry Claude khong bi dung toi (Model/Effort cua claude van trong)' ($null -eq (Get-ItemProperty "HKCU:\$rk").Model -and $null -eq (Get-ItemProperty "HKCU:\$rk").Effort)
  Reg 'Model.codex' $null; Reg 'Effort.codex' $null; M 'SyncSettings' @()
  # anh -> -i tep tam, xoa sau luot
  M 'AddFiles' @(, [string[]]@($png)); WaitFor { (F 'loading').Count -eq 0 } 30
  Reset; SendWait 'xem anh'
  $L = LogL
  Check 'codex anh (luot resume): argv co resume -i anh nam trong thu muc dinh kem da khoa (cad-mcp-att-), khong o %TEMP% (L-b), ngay truoc --skip-git-repo-check' ((($L | Where-Object { $_ -like 'ARGS|*' } | Select-Object -First 1) -match 'resume -i \S*\\cad-mcp-att-\d+_\d+\\cad_claude_img_\d+_\d+_0\.png --skip-git-repo-check [0-9a-f-]{36} -')) (($L | Where-Object { $_ -like 'ARGS|*' } | Select-Object -First 1))
  Check 'codex anh: tep ton tai LUC CHAY' (($L -join "`n") -match 'IMG\|exists:\d+\|cad_claude_img_')
  WaitFor { @(Get-ChildItem ([IO.Path]::GetTempPath()) -Filter 'cad_claude_img_*' -ErrorAction SilentlyContinue).Count -eq 0 } 10
  Check 'codex anh: tep tam bi xoa sau luot' (@(Get-ChildItem ([IO.Path]::GetTempPath()) -Filter 'cad_claude_img_*' -ErrorAction SilentlyContinue).Count -eq 0)
  # PDF (spec 2.5): codex khong nhan PDF trong tin nhan -> palette chep vao thu muc dinh kem khoa ACL, nhan neu ten + read_pdf, KHONG con "chua doc duoc"
  $pdfBytes = [IO.File]::ReadAllBytes("$Fx\doc.pdf").Length
  Reset; M 'AddFiles' @(, [string[]]@("$Fx\doc.pdf")); WaitFor { (F 'loading').Count -eq 0 } 30
  SendWait 'doc pdf'
  $L = LogL
  $attl = ($L | Where-Object { $_ -like 'ATT|set|*' } | Select-Object -First 1)
  Check 'codex PDF: CAD_CLAUDE_ATT_DIR dat o env tien trinh, thu muc cad-mcp-att- ton tai LUC CHAY co dung 1 tep pdf1-doc.pdf dung kich thuoc' ($attl -like "ATT|set|cad-mcp-att-*|files:pdf1-doc.pdf=$pdfBytes") $attl
  $stdl = ($L | Where-Object { $_ -like 'STDIN|*doc pdf*' } | Select-Object -First 1)
  Check 'codex PDF: stdin co nhan ten + read_pdf(name="pdf1-doc.pdf"), KHONG co byte PDF, KHONG "chua doc duoc", KHONG so trang' ($stdl -like '*doc.pdf*read_pdf(name="pdf1-doc.pdf", pages="1-3")*' -and $stdl -notlike '*%PDF*' -and $stdl -notlike '*chưa đọc được*' -and $stdl -notmatch '\d+ trang') $stdl
  $adir = @(Get-ChildItem ([IO.Path]::GetTempPath()) -Directory -Filter 'cad-mcp-att-*' | Where-Object { $_.Name -like ('cad-mcp-att-' + $PID + '_*') })
  Check 'codex PDF: thu muc dinh kem khoa ACL (bo thua ke) va chi mot thu muc cho phien' ($adir.Count -eq 1 -and $adir[0].GetAccessControl().AreAccessRulesProtected) ($adir.Count)
  Reset; M 'AddFiles' @(, [string[]]@("$Fx\doc.pdf")); WaitFor { (F 'loading').Count -eq 0 } 30
  SendWait 'doc pdf lai'
  $attl2 = (LogL | Where-Object { $_ -like 'ATT|set|*' } | Select-Object -First 1)
  Check 'codex PDF: cung noi dung lan hai dung lai ten (khong chep them)' ($attl2 -like "ATT|set|cad-mcp-att-*|files:pdf1-doc.pdf=$pdfBytes") $attl2
  M 'NewChat' @()
  Check 'codex PDF: Moi (NewChat) xoa thu muc dinh kem' (@(Get-ChildItem ([IO.Path]::GetTempPath()) -Directory -Filter ('cad-mcp-att-' + $PID + '_*') -ErrorAction SilentlyContinue).Count -eq 0)
  Reset; SendWait 'sau khi moi'
  # sessionProv: id do provider khac cap khong duoc dung
  $t.GetField('sessionId', $bf).SetValue($ui, '11111111-2222-3333-4444-555555555555'); $t.GetField('sessionProv', $bf).SetValue($ui, 'claude')
  Reset; SendWait 'bon'
  Check 'sessionProv: id cua claude KHONG bi dung de resume codex' ((LogL | Where-Object { $_ -like 'ARGS|*' } | Select-Object -First 1) -notlike '*resume*')
  # loi: chua dang nhap / key sai / han muc / thoat loi
  Reset; Scen 'notloggedin'; SendWait 'x'
  Check 'codex chua dang nhap: dong do co hint "go /login" va 401' ((Chat) -like '*Missing bearer*' -and (Chat) -like '*Codex chưa đăng nhập: gõ /login*') (Chat)
  Check 'codex chua dang nhap: canh bao "Reconnecting" KHONG thanh loi luot' (((Chat) -split "`n" | Where-Object { $_ -like 'Lỗi:*' }).Count -eq 1)
  Reset; Scen 'quota'; SendWait 'x'
  Check 'codex han muc: hint han muc ChatGPT' ((Chat) -like '*hạn mức*gói ChatGPT*') (Chat)
  # 3.3.2 D11: thoat som KHONG co thread.started tren luot RESUME = mat phien (kiem o phan lich su, H2 codex); luot khong resume van la loi thuong (Died)
  Reset; Scen 'exit1'; $t.GetField('sessionId', $bf).SetValue($ui, $null); SendWait 'x'
  Check 'codex thoat ma 1 + stderr "X": dong do co X, chip quay lai, het turn' ((Chat) -like '*X*' -and $null -eq (F 'turn')) (Chat)
  # guard: moi loai vi pham -> kill + dong do + bo session id
  foreach ($v in @(@('violation', 'command_execution'), @('violation_mcp', 'mcp_ngoai_autocad'), @('violation_ask', 'item_la'))) {
    Reset; Scen $v[0]; SendWait 'x'
    $pid1 = @(Pids)[-1]
    Check ("codex guard " + $v[1] + ": dong do + tien trinh bi kill + het turn") ((Chat) -like "*Codex định dùng công cụ ngoài AutoCAD ($($v[1]): *) nên đã bị dừng*" -and (Dead $pid1) -and $null -eq (F 'turn')) (Chat)
    Check ("codex guard " + $v[1] + ": session id bi bo") ($null -eq $t.GetField('sessionId', $bf).GetValue($ui))
  }
  # API key: CODEX_API_KEY chi o env tien trinh, khong o argv/stdin/nhat ky; sai key -> hint
  Reg 'AuthMode.codex' 'apikey'; Reg 'CodexKeyDpapi' ($prov.GetMethod('Protect').Invoke($null, @('codex', $ck)))
  Reset; Scen 'ok'; SendWait 'co key'
  $L = LogL
  Check 'codex API key: CODEX_API_KEY set trong tien trinh' (($L -join "`n") -match 'CODEX_API_KEY=set')
  Check 'codex API key: key KHONG nam trong argv / stdin / nhat ky tien trinh' (-not (KeyIn $log))
  Reset; Scen 'wrongkey'; SendWait 'x'
  Check 'codex key sai: hint key OpenAI + khong con chuoi key da che' ((Chat) -like '*API key OpenAI đã lưu bị từ chối*' -and (Chat) -notlike '*sk-t0-du*') (Chat)
  Reg 'AuthMode.codex' $null; Reg 'CodexKeyDpapi' $null
  # Dung
  Reset; Scen 'sleep'
  M 'Send' @('lau'); WaitFor { @(Pids).Count -ge 1 } 20
  $sp = @(Pids)[-1]
  M 'Stop' @($true, 'stopped'); WaitFor { Dead $sp } 8
  Check 'codex Dung: tien trinh bi kill, "(da dung)", het turn' ((Dead $sp) -and (Chat) -like '*(đã dừng)*' -and $null -eq (F 'turn'))

  # ============================ GOOGLE (Antigravity, agy 1.5.13) ============================
  # Cong Google (AgyWorkProblem, T20): Home thu nghiem khong duoc nam trong repo git co .agents / AGENTS.md / GEMINI.md. Bi chan -> CHI bo qua cac ca Google (in SKIP + duong dan), phan con lai van chay
  $blk = $prov.GetMethod('AgyWorkProblem', $bf, $null, [Type[]]@([string]), $null).Invoke($null, @("$home1\agy-home\work"))
  $googleOk = -not $blk
  if (-not $googleOk) { "SKIP cac ca Google: $blk (chay lai voi -TmpBase <thu muc ngoai repo git> de chay chung)" }
  if ($googleOk) {
  Reg 'Provider' $null
  Provider 'gemini' $fg
  Scen 'text'; Reset; $t.GetField('sessionId', $bf).SetValue($ui, $null)
  SendWait 'mot'
  $L = LogL
  Check 'google bat tay: initialize -> session/new -> prompt, KHONG co authenticate (D2)' ((($L -join ' ') -match 'RPC\|initialize\|1.*NEW\|.*mcp=autocad.*PROMPT\|PID=\d+\|turn=1') -and @($L | Where-Object { $_ -like 'RPC|authenticate*' }).Count -eq 0)
  Check 'google args: acp --disable-telemetry --gemini-dir <agy-home\.gemini> --include-default-customizations=false' ((($L | Where-Object { $_ -like 'START*' }) -replace '\\', '/') -like '*ARGS=acp --disable-telemetry --gemini-dir */agy-home/.gemini --include-default-customizations=false')
  Check 'google env: USERPROFILE=profile (agy-home), KHONG GEMINI_API_KEY / NO_BROWSER / GEMINI_CLI_HOME / NODE_OPTIONS / CLOUD_CODE_URL / FOO (danh sach trang R3), co ghim + cwd work' (($L -join "`n") -match 'ENV\|USERPROFILE=profile\|GEMINI_API_KEY=unset\|NO_BROWSER=unset\|GEMINI_CLI_HOME=unset\|NODE_OPTIONS=unset\|CLOUD_CODE_URL=unset\|FOO=unset\|PIN=set\|CWD_END=work\|ATT=unset') (($L | Where-Object { $_ -like 'ENV*' }) -join ' ')
  Check 'google: server MCP nhan GEMINI_API_KEY rong + USERPROFILE THAT (D10)' (($L -join "`n") -match 'MCPENV\|GEMINI_API_KEY=empty\|USERPROFILE=real')
  $sha8 = { param($s) $h = [Security.Cryptography.SHA256]::Create(); (-join ($h.ComputeHash((New-Object Text.UTF8Encoding $false).GetBytes([string]$s)) | ForEach-Object { $_.ToString('x2') })).Substring(0, 8) }
  Check 'google T4: server MCP nhan TEMP / TMP / PATH THAT cua palette (khong phai profile agy / PATH cuc bo cua agy); skill chay giong 3 bo nao' (($L -join "`n").Contains("MCPENVB|TEMP=$(& $sha8 $env:TEMP)|TMP=$(& $sha8 $env:TMP)|PATH=$(& $sha8 $env:PATH)")) (($L | Where-Object { $_ -like 'MCPENVB*' }) -join ' ')
  Check 'google: system prompt qua _meta.antigravity.systemPrompt.append (D5), khong ghi tep prompt' (($L -contains 'META|systemPrompt=present') -and -not (Test-Path "$home1\agy-home\.gemini\GEMINI.md"))
  Check 'google luot 1: chat gop chunk "google ok 1", Xong' ((Chat) -like '*google ok 1*' -and (F 'status').Text -like 'Xong*') (Chat)
  Check 'google: giu am (live con song)' ($null -ne $t.GetField('live', $bf).GetValue($ui))
  Check 'google: home riel da khoa ACL, work rong, settings + mcp_config + config.json' ((Test-Path "$home1\agy-home\.gemini\antigravity-cli\settings.json") -and (Test-Path "$home1\agy-home\.gemini\config\mcp_config.json") -and @(Get-ChildItem "$home1\agy-home\work" -Force).Count -eq 0 -and (New-Object IO.DirectoryInfo "$home1\agy-home").GetAccessControl().AreAccessRulesProtected)
  SendWait 'hai'
  $L = LogL
  Check 'google luot 2: CUNG tien trinh (1 START), khong bat tay lai' (@($L | Where-Object { $_ -like 'START*' }).Count -eq 1 -and @($L | Where-Object { $_ -like 'RPC|initialize*' }).Count -eq 1 -and (Chat) -like '*google ok 2*')
  $sid1 = (($L | Where-Object { $_ -like 'NEW|*' } | Select-Object -First 1) -split '\|')[1]
  # kill + noi lai: spawn moi + session/load, replay (gom tool_call run_command) bi bo, KHONG vi pham
  M 'KillLive' @(); Start-Sleep -Milliseconds 500
  SendWait 'ba'
  $L = LogL
  Check 'google sau kill: tien trinh MOI + session/load dung id cu, KHONG authenticate' (@($L | Where-Object { $_ -like 'START*' }).Count -eq 2 -and (($L -join "`n") -match "LOAD\|$sid1") -and @($L | Where-Object { $_ -like 'RPC|authenticate*' }).Count -eq 0)
  Check 'google load: replay lich su (TRA-LOI-CU + tool_call run_command) bi bo, khong vi pham' ((Chat) -notlike '*TRA-LOI-CU*' -and (Chat) -notlike '*định dùng công cụ*' -and (Chat) -like '*google ok*')
  # tool autocad hop le
  Reset; Scen 'ok'; SendWait 'co tool'
  Check 'google tool autocad (name mcp_autocad_*, kind other) hop le, luot Xong' ((Chat) -like '*google ok*' -and (Chat) -notlike '*định dùng công cụ*' -and (F 'status').Text -like 'Xong*') (Chat)
  # R1 (review vong 2): tien trinh am, luot 2 chi co tool (khong co chu) -> KHONG in lai cau tra loi cua luot 1
  Reset; Scen 'text'; SendWait 'r1a'; Scen 'toolonly'; SendWait 'r1b'
  Check 'google am, luot 2 chi co tool: cau cua luot 1 KHONG xuat hien lai (dung 1 lan "google ok")' (@((Chat) -split 'google ok').Count -eq 2 -and (F 'status').Text -like 'Xong*') (Chat)
  # guard R5 / D6 / D7: moi kich ban -> dong do + kill + bo session id
  foreach ($v in @(@('violation_search', 'tool_agy_la'), @('swarm_inprogress', 'tool_agy_la'), @('tc_kind_edit', 'tool_agy_la'), @('upd_unknown', 'update_la'), @('tcu_unknown_id', 'tool_update_la'), @('tcu_rename', 'tool_doi_loai'), @('perm_shell', 'permission_ngoai_autocad'), @('perm_fake_autocad', 'permission_ngoai_autocad'), @('perm_noname', 'permission_ngoai_autocad'), @('perm_read_outside', 'permission_ngoai_autocad'))) {
    Reset; Scen $v[0]; SendWait 'x'
    $gp = LastPid
    Check ("google guard " + $v[0] + ": dong do " + $v[1] + " + kill + het turn + bo session id") ((Chat) -like "*Google định dùng công cụ ngoài AutoCAD ($($v[1])*) nên đã bị dừng*" -and (Dead $gp) -and $null -eq (F 'turn') -and $null -eq $t.GetField('sessionId', $bf).GetValue($ui)) (Chat)
    if ($v[0] -like 'perm_*') { Check ("google " + $v[0] + ": client KHONG BAO GIO tra allow (deny / bi kill truoc khi fake kip ghi; deny kiem o unit test)") (-not ((LogL) -contains 'PERMREPLY|allow')) ((LogL) -join ' ; ') }
  }
  # bug 3.3.0 guard: dong do nem ten + loai tool; KHONG tu chay lai (khong START thu hai cho toi khi user gui tin moi); luot ke tiep nhan 1 lan cau nhac
  Reset; Scen 'violation_search'; SendWait 'x'
  Start-Sleep -Milliseconds 1500
  Check 'google guard: dong do co ten + loai tool "(tool_agy_la: search_web, loai other)" + cau gui lai yeu cau, KHONG co rawInput/title' (((Chat) -like '*(tool_agy_la: search_web, loại other) nên đã bị dừng*') -and ((Chat) -like '*Gửi lại yêu cầu: Google sẽ được nhắc chỉ dùng công cụ AutoCAD*')) (Chat)
  Check 'google guard: KHONG tu chay lai (dung 1 START sau vi pham)' (@((LogL) | Where-Object { $_ -like 'START*' }).Count -eq 1 -and $null -eq (F 'turn')) ((LogL) -join ' ; ')
  Reset; Scen 'text'; SendWait 'sau guard'
  $L = LogL
  Check 'google guard: luot KE TIEP sau vi pham nhan cau nhac (NUDGE|present)' ($L -contains 'NUDGE|present') ($L -join ' ; ')
  Reset; Scen 'text'; SendWait 'sau nhac'
  Check 'google guard: luot thu ba KHONG con cau nhac (nhac dung 1 lan)' (((LogL) -contains 'NUDGE|absent') -and -not ((LogL) -contains 'NUDGE|present')) ((LogL) -join ' ; ')
  # L1 (3.3.1): ten tool LA (ngoai danh sach Prov.AgyKnownTools) KHONG duoc ghi nguyen van vao cau nhac: "mot tool dung san"; ten da biet (search_web) giu ten
  M 'KillLive' @(); Reset; Scen 'violation_foreign'; $t.GetField('sessionId', $bf).SetValue($ui, $null); SendWait 'x'
  Reset; Scen 'text'; SendWait 'sau la'
  $L = LogL
  Check 'L1 google guard: vi pham tool la (X_y_la) -> luot ke tiep co cau nhac, KHONG chua "X_y", co "tool dung san", khong ten cu the' (($L -contains 'NUDGE|present') -and ($L -contains 'NUDGEDET|foreign=False|generic=True|search=False')) ($L -join ' ; ')
  M 'KillLive' @(); Reset; Scen 'violation_search'; $t.GetField('sessionId', $bf).SetValue($ui, $null); SendWait 'x'
  Reset; Scen 'text'; SendWait 'sau search'
  $L = LogL
  Check 'L1 google guard: vi pham search_web (ten da biet) -> cau nhac van giu "tool search_web", khong "tool dung san"' (($L -contains 'NUDGE|present') -and ($L -contains 'NUDGEDET|foreign=False|generic=False|search=True')) ($L -join ' ; ')
  M 'KillLive' @(); Reset; Scen 'text'; $t.GetField('sessionId', $bf).SetValue($ui, $null); SendWait 'sau nhac moi'
  $L = LogL
  Check 'google sau guard: session/new (KHONG load phien da bi tiem)' (@($L | Where-Object { $_ -like 'NEW|*' }).Count -eq 1 -and @($L | Where-Object { $_ -like 'LOAD|*' }).Count -eq 0)
  Reset; Scen 'perm_autocad'; SendWait 'x'
  $L = LogL
  Check 'google permission autocad -> allow_once; fs/* -> loi -32601; luot van Xong' (($L -contains 'PERMREPLY|allow') -and ($L -contains 'REPLY||-32601') -and (Chat) -like '*google ok*') ($L -join ' ; ')
  # loi (chuoi that, plan T9)
  Reset; Scen 'quota'; SendWait 'x'
  Check 'google han muc: hint han muc Antigravity' ((Chat) -like '*RESOURCE_EXHAUSTED*' -and (Chat) -like '*hết hạn mức của gói Google (Antigravity)*') (Chat)
  Reset; Scen 'noteligible'; SendWait 'x'
  Check 'google khong du dieu kien: hint antigravity.google' ((Chat) -like '*chưa đủ điều kiện dùng Antigravity*') (Chat)
  M 'KillLive' @(); Reset; Scen 'notloggedin'; $t.GetField('sessionId', $bf).SetValue($ui, $null); SendWait 'x'
  Check 'google chua dang nhap: -32000 -> dong do "go /login", khong giu am' (((Chat) -like '*Palette chưa đăng nhập Antigravity: gõ /login*') -and $null -eq $t.GetField('live', $bf).GetValue($ui)) (Chat)
  # Dung
  M 'KillLive' @(); Reset; Scen 'sleep'
  M 'Send' @('lau'); WaitFor { (LogL | Where-Object { $_ -like 'PROMPT*' }).Count -ge 1 } 20
  $sp = LastPid
  M 'Stop' @($true, 'stopped'); WaitFor { Dead $sp } 8
  Check 'google Dung: kill, "(da dung)", het turn' ((Dead $sp) -and (Chat) -like '*(đã dừng)*' -and $null -eq (F 'turn'))
  Reset; Scen 'text'; SendWait 'sau dung'
  Check 'google sau Dung: noi lai bang session/load (con session id)' ((LogL | Where-Object { $_ -like 'LOAD|*' }).Count -eq 1 -and (Chat) -like '*google ok*')
  # Bug 3.3.0 "gui de": agy giu <GDir>\antigravity-cli\crashes\crash_<pid>_*.log suot doi tien trinh. De lenh = kill + spawn ngay: kill PHAI cho tien trinh cu chet han truoc khi PrepareHome don GDir
  M 'KillLive' @(); Reset; Scen 'sleep'; $env:CAD_FAKE_CRASHHOLD = '1'
  M 'Send' @('de1'); WaitFor { (LogL | Where-Object { $_ -like 'PROMPT*' }).Count -ge 1 } 20
  $op = LastPid
  Check 'google de lenh: tien trinh 1 dang giu crash log' ((LogL | Where-Object { $_ -eq 'CRASHHOLD|held' }).Count -eq 1)
  Scen 'text'
  M 'Send' @('de2'); WaitFor { $null -eq (F 'turn') } 40
  $L = LogL
  Check 'google de lenh (agy giu crashes\*.log): KHONG "Khong chay duoc Google", 2 START, luot 2 co prompt, pid cu da chet, chat co tra loi' (((Chat) -notlike '*Không chạy được Google*') -and @($L | Where-Object { $_ -like 'START*' }).Count -eq 2 -and @($L | Where-Object { $_ -like 'RPC|session/prompt*' }).Count -ge 2 -and (Dead $op) -and (Chat) -like '*google ok*') ((Chat) + ' | ' + ($L -join ' ; '))
  # kill roi gui NGAY (khong nghi giua hai buoc) khi tien trinh cu dang giu crash log: kill phai cho tien trinh chet han
  $op = LastPid
  M 'KillLive' @(); Reset; Scen 'text'; SendWait 'de3'
  Check 'google kill roi gui ngay (agy giu crashes\*.log): KHONG "Khong chay duoc Google", co tra loi' (((Chat) -notlike '*Không chạy được Google*') -and (Chat) -like '*google ok*' -and (Dead $op)) (Chat)
  # HAI cua so (agy-home dung chung): agy am cua cua so 1 giu crash log -> spawn cua cua so 2 KHONG duoc vo (F3). Khi cua so 1 chet, lan spawn ke tiep don tep do
  M 'KillLive' @(); Reset; Scen 'ok'; $t.GetField('sessionId', $bf).SetValue($ui, $null)
  SendWait 'cs1'
  $ui1 = $ui
  $crashDir = "$home1\agy-home\.gemini\antigravity-cli\crashes"
  $c1 = @(Get-ChildItem "$crashDir\crash_*.log" -ErrorAction SilentlyContinue)
  Check 'hai cua so: cua so 1 giu am + dang giu 1 crash log' (($null -ne $t.GetField('live', $bf).GetValue($ui1)) -and $c1.Count -eq 1) ($c1.Count)
  Remove-Item Env:CAD_FAKE_CRASHHOLD -ErrorAction SilentlyContinue
  $ui2 = [Activator]::CreateInstance($t); $ui = $ui2
  Reset; SendWait 'cs2'
  $c2 = @(Get-ChildItem "$crashDir\crash_*.log" -ErrorAction SilentlyContinue)
  Check 'hai cua so: cua so 2 gui khi agy cua cua so 1 con song: KHONG "Khong chay duoc Google", co tra loi, crash log cua cua so 1 con nguyen' (((Chat) -notlike '*Không chạy được Google*') -and (Chat) -like '*google ok*' -and $c2.Count -eq 1 -and $c2[0].Name -eq $c1[0].Name) ((Chat) + ' | crash=' + $c2.Count)
  $ui = $ui1; M 'KillLive' @(); $ui = $ui2; M 'KillLive' @(); $t.GetField('sessionId', $bf).SetValue($ui, $null)
  Reset; SendWait 'cs3'
  $c3 = @(Get-ChildItem "$crashDir\crash_*.log" -ErrorAction SilentlyContinue)
  Check 'hai cua so: cua so 1 da chet -> spawn ke tiep don crash log cu (chong hoi quy fail-closed)' (((Chat) -notlike '*Không chạy được Google*') -and $c3.Count -eq 0) ((Chat) + ' | crash=' + $c3.Count)
  M 'KillLive' @()
  Remove-Item Env:CAD_FAKE_CRASHHOLD -ErrorAction SilentlyContinue; M 'KillLive' @(); Reset; Scen 'text'
  $ui = $ui1
  # session/new tra session id khong hop le: loi ro rang, khong giu am
  M 'KillLive' @(); Reset; Scen 'badsid'; $t.GetField('sessionId', $bf).SetValue($ui, $null)
  SendWait 'x'
  Check 'google session id khong hop le: dong do + khong giu am' ((Chat) -like '*session id không hợp lệ*' -and $null -eq $t.GetField('live', $bf).GetValue($ui)) (Chat)
  # session/load loi: roi sang session/new + ghi chu, KHONG phai loi luot
  M 'KillLive' @(); Reset; Scen 'text'; $t.GetField('sessionId', $bf).SetValue($ui, $null)
  SendWait 'mot'
  M 'KillLive' @(); Reset; Scen 'loadfail'
  SendWait 'hai'
  $L = LogL
  Check 'google session/load loi: thu LOAD roi NEW, co ghi chu, luot van Xong, khong dong do Loi' (@($L | Where-Object { $_ -like 'LOAD|*' }).Count -eq 1 -and @($L | Where-Object { $_ -like 'NEW|*' }).Count -eq 1 -and (Chat) -like '*Không mở lại được cuộc trò chuyện cũ*' -and (Chat) -like '*google ok*' -and (Chat) -notlike '*Lỗi:*' -and (F 'status').Text -like 'Xong*') (Chat)
  # fake khong tra loi initialize (chi stderr)
  M 'KillLive' @(); Reset; Scen 'silent_init'; $t.GetField('sessionId', $bf).SetValue($ui, $null)
  M 'Send' @('x'); WaitFor { $null -eq (F 'turn') } 60
  Check 'google khong tra loi initialize: dong do "Khong gui duoc ... khong phan hoi buoc initialize", khong chi la stderr' ((Chat) -like '*Google (Antigravity) không phản hồi bước initialize*' -and (Chat) -notlike '*startup warning*') (Chat)
  # anh + PDF cung luot
  M 'KillLive' @(); Reset; Scen 'text'
  M 'AddFiles' @(, [string[]]@($png, "$Fx\doc.pdf")); WaitFor { (F 'loading').Count -eq 0 } 30
  SendWait 'xem 2 tep'
  Check 'google anh+PDF: khoi image/png va image application/pdf cung luot, KHONG resource' ((LogL | Where-Object { $_ -like 'PROMPT*' }) -like '*image=True*pdf=True*resource=False*')
  # model / effort (D11): chi gui khi co trong configOptions
  M 'KillLive' @(); Reg 'Model.gemini' 'gemini-4-neon'; Reg 'Effort.gemini' 'high'; M 'SyncSettings' @(); Reset; SendWait 'm'
  $L = LogL
  Check 'google model: SETCFG|model|gemini-4-neon va SETCFG|thought_level|high, args khong co model' (($L -contains 'SETCFG|model|gemini-4-neon') -and ($L -contains 'SETCFG|thought_level|high') -and (($L | Where-Object { $_ -like 'START*' }) -notlike '*gemini-4-neon*'))
  M 'KillLive' @(); Reg 'Model.gemini' 'claude-opus-5-5'; Reg 'Effort.gemini' $null; M 'SyncSettings' @(); Reset; SendWait 'm'
  Check 'google model khong co trong goi: KHONG SETCFG, co ghi chu "Goi hien tai khong co"' (@(LogL | Where-Object { $_ -like 'SETCFG*' }).Count -eq 0 -and (Chat) -like '*Gói hiện tại không có model claude-opus-5-5*' -and (F 'status').Text -like 'Xong*') (Chat)
  M 'KillLive' @(); Reg 'Model.gemini' 'gemini-4-neon'; M 'SyncSettings' @(); Reset; Scen 'badcfg'; SendWait 'm'
  Check 'google badcfg: luot van Xong + ghi chu khong dat duoc' ((F 'status').Text -like 'Xong*' -and (Chat) -like '*Không đặt được model gemini-4-neon*') (Chat)
  Reg 'Model.gemini' $null; M 'SyncSettings' @(); M 'KillLive' @(); Scen 'text'
  # R6: lenh gach cheo bi chan voi Google
  Reset; $n0 = @(LogL | Where-Object { $_ -like 'PROMPT*' }).Count
  M 'Send' @('/browser http://x'); Start-Sleep -Milliseconds 300; Pump
  Check 'google /browser: dong do "Lenh gach cheo cua Antigravity bi tat", KHONG gui prompt, khong spawn' ((Chat) -like '*Lệnh gạch chéo của Antigravity bị tắt trong palette*' -and @(LogL | Where-Object { $_ -like 'PROMPT*' }).Count -eq $n0 -and $null -eq (F 'turn'))
  # chuyen provider: id cua codex khong dung cho google
  M 'KillLive' @(); $t.GetField('sessionId', $bf).SetValue($ui, '99999999-2222-3333-4444-555555555555'); $t.GetField('sessionProv', $bf).SetValue($ui, 'codex')
  Reset; SendWait 'x'
  Check 'chuyen provider: sessionId cua codex KHONG duoc load vao google' ((LogL | Where-Object { $_ -like 'LOAD|*' }).Count -eq 0 -and (LogL | Where-Object { $_ -like 'NEW|*' }).Count -eq 1)
  # ===== 3.3.1: dang nhap Google AN (ACP authenticate), /login code, /logout (docs\spec-login-autolink.md §4.2). Fake KHONG mo trinh duyet that; cmdkey that KHONG BAO GIO chay (TestHooks.CmdkeyExit) =====
  $hk = $hooks
  function HookSet($confirm, $exit) { $hk.GetField('Confirm').SetValue($null, [int]$confirm); $hk.GetField('CmdkeyExit').SetValue($null, [int]$exit); $hk.GetField('CmdkeyCalls').SetValue($null, '') }
  function Calls { [string]$hk.GetField('CmdkeyCalls').GetValue($null) }
  function Gen { [int]$t.GetField('LoginGen', $bf).GetValue($null) }
  function HiddenAlive { $null -ne $t.GetField('hidden', $bf).GetValue($null) }
  function AllText { (@((F 'log').Children | ForEach-Object { if ($_ -is [Windows.Controls.TextBox]) { $_.Text } elseif ($_ -is [Windows.Controls.TextBlock]) { $_.Text } }) -join "`n") }
  function AuthPid { $a = @(LogL | Where-Object { $_ -like 'AUTH|PID=*' }); if ($a.Count -gt 0) { ($a[0] -split '[|=]')[2] } }
  function Standins { @(LogL | Where-Object { $_ -like 'BROWSER|PID=*' } | ForEach-Object { ($_ -split '=')[1] }) }
  function KillStandins { foreach ($b in @(Standins)) { Stop-Process -Id ([int]$b) -Force -ErrorAction SilentlyContinue } }
  function NoFakeLeft { $bs = @(Standins); @(Get-Process -Name fake-agy -ErrorAction SilentlyContinue | Where-Object { $bs -notcontains [string]$_.Id }).Count -eq 0 }
  function WaitAuth { WaitFor { $null -ne (AuthPid) } 20 }
  function KillAllFake { Get-Process -Name fake-agy -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 200 }
  function LoginGo($sname, $cmd = '/login') { Reset; Scen $sname; $script:sw = [Diagnostics.Stopwatch]::StartNew(); M 'Send' @($cmd) }
  $leakRe = 'state=|code=|4/0|ST4TE|AbLEAK|example\.com|accounts\.google|authorization code|full URL'
  $expArgs = ([string]$prov.GetMethod('Args').Invoke($null, [object[]]@([string]'gemini', [string]$home1, $null, $null, $null, $null))) -replace '"', ''
  # kiem bat bien cua mot lan dang nhap an (spec §4.2): ARGS dung Prov.Args(gemini); dung 2 dong stdin (initialize 1 + authenticate 2), khong REPLY / PERMREPLY; meta=absent; khong lo chu cua agy
  function LoginInv($lbl) {
    $L = LogL; $p = AuthPid
    $idx = @(if ($p) { 0..($L.Count - 1) | Where-Object { $L[$_] -like 'START|PID=*' -and $L[$_] -notlike "START|PID=$p|*" } })
    $Lp = if ($idx.Count -gt 0) { @($L[0..($idx[0] - 1)]) } else { $L }   # bo phan cua tien trinh AccountInfoAi chay SAU ket cuc
    $st = @($Lp | Where-Object { $_ -like "START|PID=$p|ARGS=*" })
    Check "$lbl`: START ARGS = Prov.Args(gemini) bo dau nhay (co --include-default-customizations=false, khong --login)" ($p -and $st.Count -eq 1 -and $st[0] -eq "START|PID=$p|ARGS=$expArgs" -and $st[0] -like '*--include-default-customizations=false*' -and $st[0] -notlike '*--login*') (($st -join ' ; ') + ' | exp=' + $expArgs)
    Check "$lbl`: stdin L dung 2 dong (IN=2), RPC chi initialize|1 + authenticate|2, khong REPLY / PERMREPLY" ($p -and @($Lp | Where-Object { $_ -eq "IN|PID=$p" }).Count -eq 2 -and (@($Lp | Where-Object { $_ -like 'RPC|*' }) -join ',') -eq 'RPC|initialize|1,RPC|authenticate|2' -and @($Lp | Where-Object { $_ -like 'REPLY|*' -or $_ -like 'PERMREPLY|*' }).Count -eq 0) ($Lp -join ' ; ')
    Check "$lbl`: AUTH|PID=L|oauth-personal|meta=absent" ($p -and (@($Lp | Where-Object { $_ -like 'AUTH|*' })[0] -eq "AUTH|PID=$p|oauth-personal|meta=absent")) ($Lp -join ' ; ')
    Check "$lbl`: chat / ghi chu khong chua state= code= 4/0 URL / email / chu stderr cua agy (16)" ((AllText) -notmatch $leakRe) (AllText)
    $script:lp = $p
  }
  function EndInv($lbl, $p) {
    WaitFor { NoFakeLeft } 5
    Check "$lbl`: tien trinh L da chet, slot trong, khong con tien trinh fake nao ngoai standin" ($p -and (Dead $p) -and -not (HiddenAlive) -and (NoFakeLeft)) ("L=$p alive=" + (HiddenAlive))
  }
  $cm0 = @(Get-Process -Name cmdkey -ErrorAction SilentlyContinue).Count
  $hk.GetField('LoginTimeoutMs').SetValue($null, 3000)
  M 'KillLive' @(); HookSet 0 1; KillAllFake
  # 1: /login + login_ok -> "da dang nhap ... Google AI Pro"; L chet; standin (trinh duyet) VAN SONG (D2)
  $g0 = Gen
  LoginGo 'login_ok'; WaitFor { (AllText) -like '*Google AI Pro*' } 30
  LoginInv 'ca1 login_ok'; $p = $lp
  Check 'ca1 login_ok: ghi chu cuoi "da dang nhap" + "Google AI Pro", co ghi chu mo dau; LoginGen tang' (((AllText) -like '*đã đăng nhập*') -and ((AllText) -like '*Google AI Pro*') -and ((AllText) -like '*Đang mở đăng nhập Google trong trình duyệt*') -and (Gen) -gt $g0) (AllText)
  Start-Sleep -Milliseconds 800
  $sb = @(Standins)
  Check 'ca1 login_ok: BROWSER|PID=B VAN SONG sau ghi chu thanh cong (Job co SILENT_BREAKAWAY_OK, Kill khong giet con)' ($sb.Count -eq 1 -and -not (Dead ($sb[0]))) ($sb -join ',')
  EndInv 'ca1 login_ok' $p
  KillStandins; KillAllFake
  # 2: login_error -> khong chua "{" / "Authentication failed"
  LoginGo 'login_error'; WaitFor { (AllText) -match 'không thành công|chưa đăng nhập Antigravity' } 20
  LoginInv 'ca2 login_error'; $p = $lp
  Check 'ca2 login_error: ghi chu "khong thanh cong" hoac cau AuthHint; khong "{", khong "Authentication failed"' (((AllText) -match 'không thành công|chưa đăng nhập Antigravity') -and (AllText) -notlike '*{*' -and (AllText) -notlike '*Authentication failed*') (AllText)
  EndInv 'ca2 login_error' $p
  # 3: login_error_leak -> khong lo URL / ma / email; "(ma ?)"
  LoginGo 'login_error_leak'; WaitFor { (AllText) -like '*không thành công*' } 20
  LoginInv 'ca3 login_error_leak'; $p = $lp
  Check 'ca3 login_error_leak: ghi chu co "(mã ?)"' ((AllText) -like '*(mã ?)*') (AllText)
  EndInv 'ca3 login_error_leak' $p
  # 4, 5: luong dan ma (stderr / stdout khong phai JSON) -> kill ngay (< 3 s), N_paste co "/login code"
  foreach ($sc in @('login_paste', 'login_paste_stdout', 'login_paste_json')) {   # json = F7: loi dan ma nam trong notification JSON
    LoginGo $sc; WaitFor { (AllText) -like '*đòi dán mã*' } 20
    $el = $sw.Elapsed.TotalSeconds
    LoginInv "ca4/5 $sc"; $p = $lp
    Check "ca4/5 $sc`: ghi chu dan ma co '/login code', L bi kill trong < 3 s (khong cho 5 phut / het gio)" (((AllText) -like '*đòi dán mã*') -and ((AllText) -like '*/login code*') -and $el -lt 3) ("el=$el " + (AllText))
    EndInv "ca4/5 $sc" $p
  }
  # 6: login_spoof (co method + id) -> kill, N_spoof, khong ghi chu thanh cong, khong REPLY
  LoginGo 'login_spoof'; WaitFor { (AllText) -like '*yêu cầu lạ*' } 20
  $el = $sw.Elapsed.TotalSeconds
  LoginInv 'ca6 login_spoof'; $p = $lp
  Check 'ca6 login_spoof: N_spoof co "/login code", khong "da dang nhap", L bi kill < 3 s' (((AllText) -like '*yêu cầu lạ*') -and ((AllText) -like '*/login code*') -and (AllText) -notlike '*đã đăng nhập ·*' -and $el -lt 3) ("el=$el " + (AllText))
  EndInv 'ca6 login_spoof' $p
  # 7: login_update (session/update) -> kill ngay
  LoginGo 'login_update'; WaitFor { (AllText) -like '*yêu cầu lạ*' } 20
  $el = $sw.Elapsed.TotalSeconds
  LoginInv 'ca7 login_update'; $p = $lp
  Check 'ca7 login_update: L bi kill ngay (< 3 s), ghi chu co "/login code"' (((AllText) -like '*/login code*') -and $el -lt 3) ("el=$el " + (AllText))
  EndInv 'ca7 login_update' $p
  # 8: login_hang -> het gio (hook 3 s): N_timeout "5 phut" + "/login code"
  LoginGo 'login_hang'; WaitFor { (AllText) -like '*Không xong đăng nhập*' } 25
  LoginInv 'ca8 login_hang'; $p = $lp
  Check 'ca8 login_hang: sau ~3 s ghi chu het gio co "5 phut" + "/login code"; L bi kill' (((AllText) -like '*5 phút*') -and ((AllText) -like '*/login code*') -and $sw.Elapsed.TotalSeconds -ge 2.5) ("el=" + $sw.Elapsed.TotalSeconds)
  EndInv 'ca8 login_hang' $p
  # 9: /login lan hai trong luc login_hang -> huy: L bi kill ngay, N_cancel, khong co START moi
  LoginGo 'login_hang'; WaitAuth
  $p = AuthPid
  M 'Send' @('/login'); Pump
  Check 'ca9 /login lan hai: L bi kill ngay, ghi chu N_cancel, KHONG START moi, slot trong' ((Dead $p) -and ((AllText) -like '*Đã huỷ đăng nhập Google đang chờ.*') -and @(LogL | Where-Object { $_ -like 'START|*' }).Count -eq 1 -and -not (HiddenAlive)) ((AllText) + ' | ' + ((LogL) -join ' ; '))
  EndInv 'ca9' $p
  # 10: huy trong 1 s cho cua login_ok -> DUNG MOT ghi chu ket cuc (N_cancel), khong "da dang nhap", AccountInfoAi khong chay (khong RPC|session/new)
  LoginGo 'login_ok'; WaitAuth
  M 'Send' @('/login'); Start-Sleep -Milliseconds 2500; Pump
  $nc = @((AllText) -split "`n" | Where-Object { $_ -like '*Đã huỷ đăng nhập Google đang chờ.*' }).Count
  Check 'ca10 huy trong luc cho: dung MOT ghi chu ket cuc N_cancel, khong "da dang nhap", khong RPC|session/new (AccountInfoAi khong chay)' ($nc -eq 1 -and (AllText) -notlike '*đã đăng nhập*' -and @(LogL | Where-Object { $_ -like 'RPC|session/new*' }).Count -eq 0) ((AllText) + ' | ' + ((LogL) -join ' ; '))
  EndInv 'ca10' (AuthPid)
  KillStandins; KillAllFake
  # 11: /login code trong luc login_hang -> L bi kill, N_cancel_code, KHONG mo console (khong LOGIN|argv)
  LoginGo 'login_hang'; WaitAuth
  $p = AuthPid
  M 'Send' @('/login code'); Pump
  Start-Sleep -Milliseconds 500
  Check 'ca11 /login code khi dang cho: L bi kill, N_cancel_code, KHONG co LOGIN|argv, khong mo console' ((Dead $p) -and ((AllText) -like '*Đóng tab đăng nhập cũ, rồi gõ /login code lần nữa.*') -and @(LogL | Where-Object { $_ -eq 'LOGIN|argv' }).Count -eq 0 -and $null -eq (F 'login')) ((AllText) + ' | ' + ((LogL) -join ' ; '))
  EndInv 'ca11' $p
  # 12: /login code (khong co gi chay) -> console: ARGS co --login, co LOGIN|argv
  LoginGo 'text' '/login code'; WaitFor { (AllText) -like '*Google AI Pro*' } 30
  $L = LogL
  Check 'ca12 /login code: START co --login, co LOGIN|argv, ghi chu "Cach thu cong", khong AUTH' ((@($L | Where-Object { $_ -like 'START|*ARGS=acp --disable-telemetry --gemini-dir *--login*' -or $_ -like 'START|*ARGS=acp --login*' }).Count -ge 1) -and ($L -contains 'LOGIN|argv') -and ((AllText) -like '*Cách thủ công*') -and @($L | Where-Object { $_ -like 'AUTH|*' }).Count -eq 0) (($L -join ' ; ') + ' | ' + (AllText))
  KillAllFake
  # 13: console dang mo (console_hold): /login va /login code deu bi tu choi, console VAN SONG, khong AUTH
  LoginGo 'console_hold' '/login code'; WaitFor { @(LogL | Where-Object { $_ -eq 'LOGIN|argv' }).Count -ge 1 } 20
  $cp = (@(LogL | Where-Object { $_ -like 'START|PID=*--login*' })[0] -split '[|=]')[2]
  foreach ($c13 in @('/login', '/login code')) {
    M 'Send' @($c13); Pump
    Check "ca13 console dang mo + $c13`: ghi chu 'Cua so dang nhap dang mo', fake console van song, khong AUTH" (((AllText) -like '*Cửa sổ đăng nhập đang mở.*') -and $cp -and -not (Dead $cp) -and @(LogL | Where-Object { $_ -like 'AUTH|*' }).Count -eq 0) ((AllText) + ' | ' + ((LogL) -join ' ; '))
  }
  # 15e (cung luc): console dang mo -> /logout bi tu choi, hook cmdkey khong duoc goi
  HookSet 1 1
  M 'Send' @('/logout'); Pump
  Check 'ca15e console dang mo: /logout tu choi, CmdkeyCalls rong, console van song' (((AllText) -like '*Cửa sổ đăng nhập đang mở: đóng nó rồi gõ /logout.*') -and (Calls) -eq '' -and $cp -and -not (Dead $cp)) ((AllText) + ' | ' + (Calls))
  Scen 'text'; Stop-Process -Id ([int]$cp) -Force -ErrorAction SilentlyContinue; WaitFor { (AllText) -like '*Google AI Pro*' } 30   # console chet -> luong nen chay AccountInfoAi; doi xong truoc ca ke tiep
  KillAllFake; HookSet 0 1
  # 14: Shutdown() cua ui chu trong luc login_hang -> L chet (ui rieng: Shutdown dong hang doi doc tep cua ui do)
  $uiMain = $ui; $ui = [Activator]::CreateInstance($t)
  LoginGo 'login_hang'; WaitAuth
  $p = AuthPid
  M 'Shutdown' @(); Start-Sleep -Milliseconds 300
  Check 'ca14 Shutdown() trong luc login_hang: L chet, slot trong' ($p -and (Dead $p) -and -not (HiddenAlive) -and (NoFakeLeft)) ("L=$p")
  $ui = $uiMain; KillAllFake
  # F5 (3.3.1): huy tu cua so KHAC -> ui CHU cua slot cung nhan ghi chu ket cuc (dung 1), ui goi cung dung 1 ghi chu rieng
  $uiA = $ui; $uiB = [Activator]::CreateInstance($t)
  LoginGo 'login_hang'; WaitAuth
  $p = AuthPid
  $ui = $uiB; M 'Send' @('/login'); Pump; Pump
  $ncB = @((AllText) -split "`n" | Where-Object { $_ -like '*Đã huỷ đăng nhập Google đang chờ.*' }).Count
  $ui = $uiA; Pump
  $ncA = @((AllText) -split "`n" | Where-Object { $_ -like '*Đã huỷ đăng nhập Google đang chờ.*' }).Count
  Check 'F5 huy tu cua so B: L chet; ui B va ui chu A moi ui DUNG MOT ghi chu ket cuc "Da huy dang nhap Google dang cho."' ((Dead $p) -and $ncA -eq 1 -and $ncB -eq 1 -and -not (HiddenAlive)) ("A=$ncA B=$ncB")
  KillAllFake
  # 15: /logout (Google). Hook: Confirm / CmdkeyExit / CmdkeyCalls; KHONG chay cmdkey that
  $cmd = Join-Path ([Environment]::SystemDirectory) 'cmdkey.exe'
  #  a) Confirm=1 trong luc login_hang: dang nhap chet TRUOC hook; fake van "da dang nhap" sau hook -> "Chua dang xuat duoc", KHONG "Da dang xuat"
  HookSet 1 1
  LoginGo 'login_hang'; WaitAuth
  $p = AuthPid; $g0 = Gen
  Reset; Scen 'login_hang'   # Reset xoa log + chat; fake L van song; tu nay chi quan tam ghi chu /logout
  M 'Send' @('/logout'); WaitFor { (AllText) -like '*Chưa đăng xuất được*' } 40
  Check 'ca15a /logout Confirm=1: CmdkeyCalls DUNG MOT dong "<System32>\cmdkey.exe|/delete:gemini:antigravity|login=none", LoginGen tang' (((Calls).TrimEnd("`n") -eq "$cmd|/delete:gemini:antigravity|login=none") -and (Gen) -gt $g0) ((Calls) + ' gen=' + (Gen) + ' g0=' + $g0)
  Check 'ca15a: dang nhap an da chet; ghi chu "Chua dang xuat duoc", KHONG "Da dang xuat"' ((Dead $p) -and ((AllText) -like '*Chưa đăng xuất được*') -and (AllText) -notlike '*Đã đăng xuất*') (AllText)
  KillAllFake
  #  F2: /logout lan hai trong luc lan dau con chay -> bi tu choi, KHONG co lenh cmdkey thu hai
  HookSet 1 1; Reset; Scen 'login_hang'
  M 'Send' @('/logout'); M 'Send' @('/logout'); WaitFor { (AllText) -like '*Chưa đăng xuất được*' } 40
  Check 'F2 /logout lan hai khi lan dau con chay: "Dang dang xuat Google.", CmdkeyCalls van DUNG MOT dong' (((AllText) -like '*Đang đăng xuất Google.*') -and @((Calls) -split "`n" | Where-Object { $_ }).Count -eq 1) ((AllText) + ' | ' + (Calls))
  KillAllFake
  #  b) Confirm=0 -> khong hook, "Da huy dang xuat."
  HookSet 0 1; Reset
  M 'Send' @('/logout'); Pump
  Check 'ca15b Confirm=0: CmdkeyCalls rong, ghi chu "Đã huỷ đăng xuất."' ((Calls) -eq '' -and (AllText) -like '*Đã huỷ đăng xuất.*') ((AllText) + ' | ' + (Calls))
  #  c) /logout x -> bi luat gach cheo chan, khong hook
  HookSet 1 1; Reset
  M 'Send' @('/logout x'); Pump
  Check 'ca15c /logout x: bi luat gach cheo chan, CmdkeyCalls rong' ((Calls) -eq '' -and (AllText) -like '*Lệnh gạch chéo của Antigravity bị tắt trong palette*') ((AllText) + ' | ' + (Calls))
  #  d) provider Claude: /logout khong goi hook (Confirm=1: neu co goi thi se thay dong)
  Provider 'claude' $fk; Scen 'text'; Reset
  M 'Send' @('/logout'); WaitFor { $null -eq (F 'turn') } 20; Pump
  Check 'ca15d provider Claude: /logout khong goi hook cmdkey' ((Calls) -eq '') (Calls)
  M 'KillLive' @(); Provider 'gemini' $fg; M 'KillLive' @(); KillAllFake
  #  e) (xem ca15e o tren: console dang mo)
  #  f) A5: logged_out (session/new -> -32000) -> "Da dang xuat Google"; dung 1 lenh cmdkey
  HookSet 1 1; Reset; Scen 'logged_out'
  M 'Send' @('/logout'); WaitFor { (AllText) -like '*Đã đăng xuất Google*' } 40
  Check 'ca15f logged_out + Confirm=1: ghi chu "Đã đăng xuất Google", CmdkeyCalls DUNG MOT dong' (((AllText) -like '*Đã đăng xuất Google*') -and @((Calls) -split "`n" | Where-Object { $_ }).Count -eq 1) ((AllText) + ' | ' + (Calls))
  Scen 'text'; KillAllFake
  #  g) A3: dang dang xuat (logoutBusy) -> Live Spawn Google ném, khong spawn; /login va /logout bi tu choi
  $lb = $t.GetField('logoutBusy', $bf)
  $lb.SetValue($null, 1)
  try {
    Reset; HookSet 1 1
    M 'Send' @('/login'); Pump
    Check 'ca15g /login khi logoutBusy: tu choi "Dang dang xuat Google, doi xong roi go /login."' (((AllText) -like '*Đang đăng xuất Google, đợi xong rồi gõ /login.*') -and @(LogL | Where-Object { $_ -like 'START|*' }).Count -eq 0) (AllText)
    Reset
    M 'Send' @('/logout'); Pump
    Check 'ca15g /logout khi logoutBusy: tu choi "Dang dang xuat Google.", hook khong goi' (((AllText) -like '*Đang đăng xuất Google.*') -and (Calls) -eq '') ((AllText) + ' | ' + (Calls))
    Reset; Scen 'text'
    M 'Send' @('gui trong luc dang xuat'); WaitFor { $null -eq (F 'turn') } 15; Pump
    Check 'ca15g A3: gui tin khi logoutBusy -> "Dang dang xuat Google, doi xong roi gui.", KHONG spawn (khong START)' (((AllText) -like '*Đang đăng xuất Google, đợi xong rồi gửi.*') -and @(LogL | Where-Object { $_ -like 'START|*' }).Count -eq 0) ((AllText) + ' | ' + ((LogL) -join ' ; '))
  } finally { $lb.SetValue($null, 0) }
  Check '15: khong tien trinh cmdkey.exe nao duoc tao suot cac ca (hook tra loi thay)' (@(Get-Process -Name cmdkey -ErrorAction SilentlyContinue).Count -eq $cm0) ''
  HookSet 0 1; $hk.GetField('LoginTimeoutMs').SetValue($null, 0)
  KillAllFake; M 'KillLive' @(); Scen 'text'; $t.GetField('sessionId', $bf).SetValue($ui, $null)
  }  # het if ($googleOk)
  # ============================ SKILL DUNG CHUNG CHO 3 BO NAO (K9: spec-skills-shared 11.4, 12.4, 13.2) ============================
  # Cung 1 Home thu nghiem ($home1): Claude / Codex / Google doc CUNG chi muc skill. Fake ghi SKILLSHA (SHA-256 8 hex cua khoi <skill_index_K>) va SKILLENV (CAD_CLAUDE_SKILLS).
  $skills = Join-Path $home1 '.claude\skills'
  $attach = $asm.GetType('ClaudeCad.Attach', $true)
  function NewSk($name, $desc, [bool]$dis = $false) {
    $d = Join-Path $skills $name; New-Item -ItemType Directory -Force $d | Out-Null
    $fm = "---`nname: $name`ndescription: $desc`n" + $(if ($dis) { "disable-model-invocation: true`n" } else { '' }) + "---`nNoi dung skill $name.`n"
    [IO.File]::WriteAllText("$d\SKILL.md", $fm, (New-Object Text.UTF8Encoding $false))
  }
  function RmSk($name) { Remove-Item -Recurse -Force (Join-Path $skills $name) }
  function RmAllSk { foreach ($d in @(Get-ChildItem $skills -Directory -ErrorAction SilentlyContinue)) { Remove-Item -Recurse -Force $d.FullName } }
  function ExpSha {   # SHA8 cua khoi chi muc, tinh tu SkillState.Text do C# dung (cung quy tac cat khoi voi fake)
    $S = $attach.GetMethod('ScanSkills', [Type[]]@([string])).Invoke($null, [object[]]@([string]$home1))
    $m = [regex]::Match($S.Text, '<skill_index_[^>]*>[\s\S]*?</skill_index_[^>]*>')
    if (-not $m.Success) { return 'none' }
    $h = [Security.Cryptography.SHA256]::Create()
    (-join ($h.ComputeHash((New-Object Text.UTF8Encoding $false).GetBytes($m.Value)) | ForEach-Object { $_.ToString('x2') })).Substring(0, 8)
  }
  function LogVal($key) { $m = @(LogL | Where-Object { $_ -like "$key|*" }); if ($m.Count -gt 0) { ($m[-1] -split '\|', 2)[1] } else { 'absent' } }
  function Brain($p) { $e = @{ claude = $fk; codex = $fc; gemini = $fg }[$p]; Provider $p $e }
  function Fresh($p) { Brain $p; M 'KillLive' @(); $t.GetField('sessionId', $bf).SetValue($ui, $null); Scen 'text' }
  function Stages($p) {
    RmAllSk; NewSk 'a' 'Mo ta a'
    Fresh $p
    $r = @{}
    Reset; SendWait 'k9-1'; $r.sha1 = LogVal 'SKILLSHA'; $r.env1 = LogVal 'SKILLENV'; $r.pid1 = LastPid; $r.exp1 = ExpSha
    Reset; SendWait 'k9-2'; $r.pid2 = LastPid; $r.new2 = @(LogL | Where-Object { $_ -like 'SKILLSHA|*' }).Count
    NewSk 'a' 'Mo ta a da sua'
    Reset; SendWait 'k9-3'; $r.sha3 = LogVal 'SKILLSHA'; $r.env3 = LogVal 'SKILLENV'; $r.pid3 = LastPid; $r.exp3 = ExpSha
    NewSk 'b' 'Chi goi bang slash' $true
    Reset; SendWait 'k9-4'; $r.sha4 = LogVal 'SKILLSHA'; $r.env4 = LogVal 'SKILLENV'; $r.pid4 = LastPid
    RmSk 'a'
    Reset; SendWait 'k9-5'; $r.env5 = LogVal 'SKILLENV'
    $r
  }
  $R = @{}
  $brains = @('claude', 'codex') + $(if ($googleOk) { 'gemini' })
  foreach ($p in $brains) { $R[$p] = Stages $p }
  $c = $R.claude; $x = $R.codex; $g = $R.gemini
  if (-not $googleOk) { $g = $c }  # khong co Google: dung lai so lieu claude (cung quy tac giu am) de cac phep so khop 3 bo nao khong doi
  Check 'skill dong bo luot 1: SKILLSHA ca 3 bo nao bang nhau va bang SHA cua S.Text (C#), co chi muc that' (($c.sha1 -eq $x.sha1) -and ($x.sha1 -eq $g.sha1) -and $c.sha1 -eq $c.exp1 -and $c.exp1 -ne 'none' -and $c.exp1 -match '^[0-9a-f]{8}$') "claude=$($c.sha1) codex=$($x.sha1) gemini=$($g.sha1) exp=$($c.exp1)"
  Check 'skill dong bo luot 1: SKILLENV=a o ca 3' ($c.env1 -eq 'a' -and $x.env1 -eq 'a' -and $g.env1 -eq 'a') "claude=$($c.env1) codex=$($x.env1) gemini=$($g.env1)"
  Check 'skill khong sua gi: claude + google giu am (cung pid, khong khoi dong lai); codex moi luot 1 tien trinh moi' (($c.pid2 -eq $c.pid1) -and ($c.new2 -eq 0) -and ($g.pid2 -eq $g.pid1) -and ($g.new2 -eq 0) -and ($x.pid2 -ne $x.pid1)) "claude $($c.pid1)/$($c.pid2) google $($g.pid1)/$($g.pid2) codex $($x.pid1)/$($x.pid2)"
  Check 'skill sua mo ta a: SKILLSHA moi (khac luot 1), bang nhau o ca 3 va bang SHA cua S.Text' (($c.sha3 -eq $x.sha3) -and ($x.sha3 -eq $g.sha3) -and $c.sha3 -eq $c.exp3 -and $c.sha3 -ne $c.sha1) "claude=$($c.sha3) codex=$($x.sha3) gemini=$($g.sha3) exp=$($c.exp3)"
  Check 'skill sua mo ta a: claude + google co pid MOI (Stamp doi)' (($c.pid3 -ne $c.pid2) -and ($g.pid3 -ne $g.pid2))
  Check 'skill them b (disable-model-invocation): SKILLSHA khong doi, SKILLENV=a,b o ca 3, claude + google pid moi (Stamp co Env)' (($c.sha4 -eq $c.sha3) -and ($x.sha4 -eq $x.sha3) -and ($g.sha4 -eq $g.sha3) -and ($c.env4 -eq 'a,b' -and $x.env4 -eq 'a,b' -and $g.env4 -eq 'a,b') -and ($c.pid4 -ne $c.pid3) -and ($g.pid4 -ne $g.pid3)) "sha4 $($c.sha4)/$($x.sha4)/$($g.sha4) env4 $($c.env4)/$($x.env4)/$($g.env4)"
  Check 'skill xoa a: SKILLENV=b o ca 3' ($c.env5 -eq 'b' -and $x.env5 -eq 'b' -and $g.env5 -eq 'b') "claude=$($c.env5) codex=$($x.env5) gemini=$($g.env5)"

  # bao loi: skill hong c -> 1 dong vang + hang Skill "1 skill, 1 loi"; luot ke tiep KHONG in lai; /c -> dong do, khong spawn, o nhap giu chu
  RmAllSk; NewSk 'a' 'Mo ta a'
  New-Item -ItemType Directory -Force (Join-Path $skills 'c') | Out-Null
  [IO.File]::WriteAllText((Join-Path $skills 'c\SKILL.md'), "---`nname: c`ndescription: hong khong dong frontmatter`n", (New-Object Text.UTF8Encoding $false))
  Fresh 'claude'; Reset; SendWait 'k9-y1'
  Check 'skill hong c: MOT dong vang "Co skill bi bo" co c + hang Skill "1 skill, 1 loi"' (@((Chat) -split "`n" | Where-Object { $_ -like 'Có skill bị bỏ*' -and $_ -like '*c (*' }).Count -eq 1 -and (F 'skillStatus').Text -eq '1 skill, 1 lỗi') ((Chat) + ' | ' + (F 'skillStatus').Text)
  Reset; SendWait 'k9-y2'
  Check 'skill hong c: luot ke tiep KHONG in lai dong vang' ((Chat) -notlike '*Có skill bị bỏ*') (Chat)
  foreach ($p in $brains) {
    Brain $p; Reset
    $inp = F 'input'; $inp.Text = '/c'
    M 'Send' @('/c'); Start-Sleep -Milliseconds 300; Pump
    Check "$p /c (skill hong): dong do co ly do, KHONG spawn / KHONG gui, het turn, o nhap giu '/c'" (((Chat) -like '*Skill "c" không dùng được*') -and @(Pids).Count -eq 0 -and @(LogL | Where-Object { $_ -like 'START*' -or $_ -like 'ARGS|*' -or $_ -like 'PROMPT*' }).Count -eq 0 -and $null -eq (F 'turn') -and $inp.Text -eq '/c') (Chat)
    $inp.Clear()
  }
  # skillerr: server ghi "missing|zz" + 1 dong rac vao <PIN>.skillerr -> 1 dong do hang cho zz + 1 dong "khong doc duoc"; tep bi xoa; perf load_err:1
  foreach ($p in $brains) {
    Fresh $p; Reset; Scen 'skillerr'; SendWait 'k9-e'
    Check "$p skillerr: dong do hang cho zz (cau hang, khong ten tep)" (((Chat) -like '*Skill "zz" không nạp được cho AI: không tìm thấy skill*') -and ((Chat) -like '*Có báo lỗi skill không đọc được.*')) (Chat)
    Check "$p skillerr: tep .skillerr bi xoa sau khi doc" (-not (Test-Path ((F 'PinFile') + '.skillerr')))
  }
  Scen 'text'
  # S10 (12.4): save_skill (python), NewSkill, ImportSkill KHONG dung toi agy-home / codex-home; Work Google rong; khong co .agents / AGENTS.md / GEMINI.md o Home + cha trong pham vi test
  function Snap($d) { @(Get-ChildItem $d -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName.Substring($d.Length) + '|' + $(if ($_.PSIsContainer) { 'd' } else { [string]$_.Length + '|' + $_.LastWriteTimeUtc.Ticks }) } | Sort-Object) -join "`n" }
  function SnapAll { (Snap "$home1\agy-home") + "`n##`n" + (Snap "$home1\codex-home") }
  M 'KillLive' @()
  $s0 = SnapAll
  $env:CAD_CLAUDE_SKILL_DRAFTS = Join-Path $home1 'skill-nhap'
  $sv = & $python -I -B (Join-Path $Repo 'tests\save_skill_once.py') 'ban-nhap-k9' 2>&1
  Remove-Item Env:\CAD_CLAUDE_SKILL_DRAFTS -ErrorAction SilentlyContinue
  $nsf = $attach.GetMethod('NewSkill').Invoke($null, [object[]]@([string]$skills))
  $imp = Join-Path $tmp 'nap\skill-nap-k9'; New-Item -ItemType Directory -Force $imp | Out-Null
  [IO.File]::WriteAllText("$imp\SKILL.md", "---`nname: skill-nap-k9`ndescription: Mo ta nap`n---`nNoi dung.`n", (New-Object Text.UTF8Encoding $false))
  $ia = [object[]]@([string]$imp, [string]$skills, $false, $null, $null, $null)
  $impOk = $attach.GetMethod('ImportSkill').Invoke($null, $ia)
  Check 'S10: save_skill (python) ghi duoc ban nhap trong Home, NewSkill + ImportSkill thanh cong' (($sv -join ' ') -like '*OK*' -and (Test-Path "$home1\skill-nhap\ban-nhap-k9\SKILL.md") -and (Test-Path $nsf) -and $impOk -and (Test-Path "$skills\skill-nap-k9\SKILL.md")) (($sv -join ' ') + " | import=$impOk why=$($ia[4])")
  Check 'S10: cay agy-home + codex-home truoc / sau save_skill, NewSkill, ImportSkill BANG NHAU' ((SnapAll) -eq $s0) 'khac nhau'
  $wp2 = $prov.GetMethod('AgyWorkProblem', $bf, $null, [Type[]]@([string], [string]), $null).Invoke($null, [object[]]@("$home1\agy-home\work", [string]$tmp))
  Check 'S10: AgyWorkProblem(work, floor=thu muc thu nghiem) == null sau khi tao / nap skill' ($null -eq $wp2) $wp2
  Check 'S10: khong co .agents / AGENTS.md / GEMINI.md o Home va thu muc cha thu nghiem' (@(foreach ($dd in @($home1, $tmp)) { foreach ($nn in '.agents', 'AGENTS.md', 'GEMINI.md', 'CLAUDE.md') { if (Test-Path (Join-Path $dd $nn)) { "$dd\$nn" } } }).Count -eq 0)

  # nhat ky hieu nang: co prov, khong key
  Start-Sleep -Milliseconds 800
  $perf = Get-Content "$home1\logs\perf.jsonl" -Raw -ErrorAction SilentlyContinue
  Check 'perf.jsonl: dong codex + gemini co "prov", khong key, khong ten tep' ($perf -match '"prov":"codex"' -and ($perf -match '"prov":"gemini"' -or -not $googleOk) -and $perf -notmatch [regex]::Escape($ck) -and $perf -notmatch 'anh\.png')
  Check 'perf.jsonl: pdf_read (ms/pages/bytes) cho luot codex co PDF, khong ten tep PDF' ($perf -match '"pdf_read":\[\{"ms":\d+,"pages":null,"bytes":\d+\}\]' -and $perf -notmatch 'doc\.pdf')
  Check 'perf.jsonl: vi pham guard ghi "viol":"tool_agy_la:search_web:other" (chi ten + loai da lam sach)' ($perf -match '"viol":"tool_agy_la:search_web:other"')
  Check 'perf.jsonl: co ca status error (guard) va ok' ($perf -match '"status":"error"' -and $perf -match '"status":"ok"')
  Check 'perf.jsonl: skillerr -> "skills":{n:1,bad:1,...,load_err:1} o ca 3 bo nao (>= 3 dong), khong ten skill' (@($perf -split "`n" | Where-Object { $_ -match '"skills":\{"n":1,"bad":1,"ch":\d+,"ms":\d+,"load_err":1\}' }).Count -ge $brains.Count -and $perf -notmatch 'zz|Mo ta')
  }  # het if ($Only -ne 'history')

  # ============================ LICH SU THEO BAN VE (3.3.2 lo B2: docs\spec-chat-history.md H1, H5-H10) ============================
  # Moi ClaudeUi co docName gia (Func<string>) -> khoa History.Key; Home thu nghiem -> $home1\history. Chay rieng: -Only history
  $histT = $asm.GetType('ClaudeCad.History', $true)
  $histDir = Join-Path $home1 'history'
  $fsid = 'c1a0de00-0000-4000-8000-00000000f4c1'   # session_id co dinh cua FakeClaude (system/init)
  function HKey($name) { $histT.GetMethod('Key').Invoke($null, [object[]]@([string]$name)) }
  function HFile($name) { Join-Path $histDir ((HKey $name) + '.jsonl') }
  function HRecs($name) { $f = HFile $name; if (-not (Test-Path $f)) { return @() }; @(Get-Content $f -Encoding UTF8 | Where-Object { $_ } | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } }) }   # dong hong (H9) bi bo
  function FLen($name) { $f = HFile $name; if (Test-Path $f) { (Get-Item $f).Length } else { -1 } }   # -1 = khong co tep
  function FRaw($name) { $f = HFile $name; if (Test-Path $f) { Get-Content $f -Raw -Encoding UTF8 } else { '' } }
  function HLast($name, $type) { @(HRecs $name | Where-Object { $_.t -eq $type })[-1] }
  $script:hn = 0
  function NewDoc { $script:hn++; "C:\cadtest-hist\$([guid]::NewGuid().ToString('N'))\ban-ve-$($script:hn).dwg" }
  function NewUi($holder) {
    $script:hn++
    $fn = [Func[string]]({ $holder.n }.GetNewClosure())
    [Activator]::CreateInstance($t, [object[]]@($fn, (100 + $script:hn)))
  }
  function SetBrain($p, $exe) { Reg 'Provider' $p; $t.GetField('ExeOverride', $bf).SetValue($null, $exe) }
  function Txt($x) {
    if ($x -is [Windows.Controls.TextBox]) { return $x.Text }
    if ($x -is [Windows.Controls.TextBlock]) { return $x.Text }
    $o = @(); if ($x -is [Windows.DependencyObject]) { foreach ($c in [Windows.LogicalTreeHelper]::GetChildren($x)) { $o += Txt $c } }; $o
  }
  function AllChat { (@((F 'log').Children | ForEach-Object { Txt $_ }) -join "`n") }
  function Dim07 { @((F 'log').Children | Where-Object { $_.Opacity -eq 0.7 }).Count }
  function Sid { F 'sessionId' }
  Scen 'ok'

  if ($Only -ne 'provider-switch') {
  # ---- H1 Claude: 1 luot -> Shutdown -> UI moi cung docName: lich su hien mo, luot ke --resume dung id cu
  SetBrain 'claude' $fk; Reset
  $d1 = @{ n = (NewDoc) }
  $ui = NewUi $d1
  Check 'H1 claude: ban ve moi, khong co lich su -> Welcome' ((AllChat) -like '*Chọn một gợi ý*' -and (Dim07) -eq 0)
  SendWait 'cau-mot'
  $ty = (HRecs $d1.n | ForEach-Object { $_.t }) -join ''
  Check 'H1 claude: tep co c, u, a, s (sid)' ($ty -match 'c' -and $ty -match 'u' -and $ty -match 'a' -and $ty -match 's') $ty
  Check 'H1 claude: s co sid cua fake + p=claude' ((HLast $d1.n 's').sid -eq $fsid -and (HLast $d1.n 's').p -eq 'claude')
  Check 'H1 claude: u dung chu da go (khong co [Ban ve lam viec])' ((HLast $d1.n 'u').text -eq 'cau-mot')
  Check 'H1 claude: tep khong co duong dan DWG' ((FRaw $d1.n) -ne '' -and (FRaw $d1.n) -notmatch 'cadtest-hist|\.dwg')
  M 'Shutdown' @()
  $ui = NewUi $d1
  $c1 = AllChat
  Check 'H1 claude: UI moi hien lich su giua 2 dong phan cach, khong Welcome' ($c1 -like '*Lịch sử lần trước*' -and $c1 -like '*cau-mot*' -and $c1 -like '*claude ok 1*' -and $c1 -like '*Hết lịch sử*' -and $c1 -notlike '*Chọn một gợi ý*') $c1
  Check 'H1 claude: tin cu Opacity 0.7' ((Dim07) -ge 2) (Dim07)
  Check 'H1 claude: nap sid tu dia (sidFromDisk)' ((Sid) -eq $fsid -and (F 'sidFromDisk') -eq $true)
  Reset
  SendWait 'cau-hai'
  Check 'H1 claude: luot ke --resume <sid cu>' ((LogL) -contains "RESUME|$fsid") ((LogL) -join ' ')
  Check 'H1 claude: sidFromDisk tat sau khi phat init' ((F 'sidFromDisk') -eq $false)
  Check 'H1 claude: tep co 2 u (cau-mot, cau-hai) cung hoi thoai 1' ((@(HRecs $d1.n | Where-Object { $_.t -eq 'u' }).Count -eq 2) -and (@(HRecs $d1.n | Where-Object { $_.t -eq 'c' }).Count -eq 1))
  M 'Shutdown' @()

  # ---- H1 Codex
  SetBrain 'codex' $fc; Reset
  $d2 = @{ n = (NewDoc) }
  $ui = NewUi $d2
  SendWait 'hoi-mot'
  $tid = (HLast $d2.n 's').sid
  Check 'H1 codex: s co thread id GUID + p=codex' ($tid -match '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$' -and (HLast $d2.n 's').p -eq 'codex') $tid
  M 'Shutdown' @()
  $ui = NewUi $d2
  $c2 = AllChat
  Check 'H1 codex: UI moi hien lich su (hoi-mot + codex ok)' ($c2 -like '*Lịch sử lần trước*' -and $c2 -like '*hoi-mot*' -and $c2 -like '*codex ok*' -and (Dim07) -ge 2) $c2
  Check 'H1 codex: nap sid' ((Sid) -eq $tid)
  Reset
  SendWait 'hoi-hai'
  $L = LogL
  Check 'H1 codex: luot ke exec resume <thread> va THREAD resumed=True' ((($L | Where-Object { $_ -like 'ARGS|*' } | Select-Object -First 1) -like "*resume --skip-git-repo-check $tid -") -and ($L -contains "THREAD|$tid|resumed=True")) ($L -join ' ')
  M 'Shutdown' @()

  # ---- H5: lich su p=codex, dang dung claude -> khong --resume, ghi chu
  SetBrain 'claude' $fk; Reset
  $ui = NewUi $d2
  $c5 = AllChat
  Check 'H5: ghi chu "Lan truoc dung Codex. Dang dung Claude"' ($c5 -like '*Lần trước dùng Codex. Đang dùng Claude*') $c5
  Check 'H5: khong nap sid cua hang khac' ($null -eq (Sid) -and (F 'sidFromDisk') -eq $false)
  Check 'H5: van hien lich su cu' ($c5 -like '*hoi-mot*')
  Reset
  SendWait 'doi-claude'
  Check 'H5: luot ke khong --resume' ((LogL) -contains 'RESUME|none') ((LogL) -join ' ')
  M 'Shutdown' @()

  }
  # ---- H6: doi provider (combo that): log + tep con, s:null r:doi, khong xoa man hinh
  SetBrain 'codex' $fc; Reset
  $d6 = @{ n = (NewDoc) }
  $ui = NewUi $d6
  SendWait 'h6-mot'
  $sid6 = (HLast $d6.n 's').sid
  $before6 = @(HRecs $d6.n).Count
  (F 'provider').SelectedIndex = 0   # Claude (Prov.All[0])
  $r6 = HLast $d6.n 's'
  Check 'H6: doi provider -> s:null r:doi (p = bo nao cu) vao tep' ($null -eq $r6.sid -and $r6.r -eq 'doi' -and $r6.p -eq 'codex') ($r6 | ConvertTo-Json -Compress)
  Check 'H6: log KHONG bi xoa + co ghi chu doi' ((AllChat) -like '*h6-mot*' -and (AllChat) -like '*Đã chuyển sang Claude: AI bắt đầu phiên mới*') (AllChat)
  Check 'H6: tep con, khong them hoi thoai c' ((Test-Path (HFile $d6.n)) -and @(HRecs $d6.n | Where-Object { $_.t -eq 'c' }).Count -eq 1)
  Check 'H6: sessionId bo' ($null -eq (Sid))
  # Change the real provider selector without clearing the transcript or sending data to a service.
  $selector = F 'provider'
  foreach ($index in 1..($selector.Items.Count - 1)) {
    $selector.SelectedIndex = $index
    $transcript = AllChat
    Check ("H6: same DWG keeps user and assistant messages, provider " + $index) ($transcript -like '*h6-mot*' -and $transcript -like '*codex ok*') $transcript
  }
  $selector.SelectedIndex = 0
  $t.GetField('ExeOverride', $bf).SetValue($null, $fk)
  SendWait 'h6-hai'
  Check 'H6: both turns visible after provider switch' ((AllChat) -like '*h6-mot*codex ok*h6-hai*claude ok*') (AllChat)
  Check 'H6: luot ke khong resume' ((LogL) -contains 'RESUME|none') ((LogL) -join ' ')
  Check 'H6: tep ghi tiep trong hoi thoai 1 (u h6-hai)' ((@(HRecs $d6.n | Where-Object { $_.t -eq 'u' -and $_.c -eq 1 }).Count -eq 2))
  M 'Shutdown' @()

  if ($Only -ne 'provider-switch') {
  # ---- H7: Moi -> tep con, c:2; UI moi chi hien hoi thoai 2 (Welcome neu rong) + dong "Con N hoi thoai cu hon"
  SetBrain 'claude' $fk; Reset
  $d7 = @{ n = (NewDoc) }
  $ui = NewUi $d7
  SendWait 'h7-mot'
  M 'NewChat' @()
  $rs = @(HRecs $d7.n)
  Check 'H7: Moi giu tep, them {"t":"c","c":2}, s:null r:moi o hoi thoai 1' ((Test-Path (HFile $d7.n)) -and (@($rs | Where-Object { $_.t -eq 'c' -and $_.c -eq 2 }).Count -eq 1) -and (@($rs | Where-Object { $_.t -eq 's' -and $_.c -eq 1 -and $_.r -eq 'moi' -and $null -eq $_.sid }).Count -eq 1)) ($rs | ConvertTo-Json -Compress)
  Check 'H7: Moi xoa man hinh, hien Welcome' ((AllChat) -like '*Chọn một gợi ý*' -and (AllChat) -notlike '*h7-mot*')
  M 'Shutdown' @()
  $ui = NewUi $d7
  $c7 = AllChat
  Check 'H7: UI moi chi hien hoi thoai 2 (rong -> Welcome), khong thay h7-mot' ($c7 -like '*Chọn một gợi ý*' -and $c7 -notlike '*h7-mot*' -and $c7 -notlike '*Lịch sử lần trước*') $c7
  Check 'H7: dong "Con 1 hoi thoai cu hon"' ($c7 -like '*Còn 1 hội thoại cũ hơn*') $c7
  Check 'H7: sau Moi khong nap sid (khong resume)' ($null -eq (Sid))
  Reset
  SendWait 'h7-hai'
  Check 'H7: luot ke khong resume; u ghi vao hoi thoai 2, khong them c lan nua' ((LogL) -contains 'RESUME|none' -and @(HRecs $d7.n | Where-Object { $_.t -eq 'u' -and $_.c -eq 2 }).Count -eq 1 -and @(HRecs $d7.n | Where-Object { $_.t -eq 'c' -and $_.c -eq 2 }).Count -eq 1)
  M 'Shutdown' @()
  $ui = NewUi $d7
  $c7b = AllChat
  Check 'H7: lan mo sau: hien hoi thoai 2 (h7-hai), khong hien hoi thoai 1' ($c7b -like '*h7-hai*' -and $c7b -notlike '*h7-mot*' -and $c7b -like '*Còn 1 hội thoại cũ hơn*') $c7b
  M 'Shutdown' @()

  # ---- H8: 2 UI cung docName -> UI 2 chi xem: ghi chu, KHONG ghi tep, KHONG --resume sid dia
  Reset
  $d8 = @{ n = (NewDoc) }
  $u1 = NewUi $d8; $ui = $u1
  SendWait 'h8-mot'
  $sz8 = (FLen $d8.n); $n8 = @(HRecs $d8.n).Count
  $u2 = NewUi $d8; $ui = $u2
  Check 'H8: UI 2 nap sid tu dia (truoc khi gui)' ((Sid) -eq $fsid -and (AllChat) -like '*h8-mot*')
  Reset
  SendWait 'h8-hai'
  Check 'H8: UI 2 ghi chu "dang mo o cua so khac"' ((AllChat) -like '*đang mở ở cửa sổ khác*') (AllChat)
  Check 'H8: UI 2 KHONG --resume sid dia' ((LogL) -contains 'RESUME|none') ((LogL) -join ' ')
  Check 'H8: UI 2 khong ghi tep (so byte + so ban ghi khong doi)' ((FLen $d8.n) -eq $sz8 -and $sz8 -gt 0 -and @(HRecs $d8.n).Count -eq $n8)
  $ui = $u2; M 'Shutdown' @()
  Check 'H8: Shutdown cua UI chi doc khong xoa / doi tep' ((Test-Path (HFile $d8.n)) -and (FLen $d8.n) -eq $sz8)
  $ui = $u1; M 'Shutdown' @()

  # ---- H9: tep hong dat san -> UI mo, hien phan hop le
  $d9 = @{ n = (NewDoc) }
  $f9 = HFile $d9.n
  New-Item -ItemType Directory -Force $histDir | Out-Null
  [IO.File]::WriteAllText($f9, ('{"t":"u","c":1,"ts":"2026-01-01T07:00:00Z","text":"h9-hop-le"}' + "`n" + 'RAC {{{' + "`n" + '{"t":"a","c":1,"ts":"2026-01-01T07:00:05Z","text":"h9-tra-loi"}' + "`n" + '{"t":"u","c":1,"text":123}' + "`n" + '{"t":"u","c":1,"ts":"2026-01-01T07:01:00Z","text":"cut'), (New-Object Text.UTF8Encoding $false))
  $ui9 = $null
  try { $ui = NewUi $d9; $ui9 = $ui } catch { }
  Check 'H9: UI mo duoc voi tep hong (khong nem)' ($null -ne $ui9)
  $c9 = if ($ui9) { AllChat } else { '' }
  Check 'H9: hien phan hop le (u + a), bo dong rac / text:123 / dong cut' ($c9 -like '*h9-hop-le*' -and $c9 -like '*h9-tra-loi*' -and $c9 -notlike '*cut*' -and $c9 -notlike '*123*' -and $c9 -like '*Lịch sử lần trước*') $c9
  Reset
  SendWait 'h9-gui'
  Check 'H9: ghi tiep sau dong cut khong dinh vao dong cut' ((@(HRecs $d9.n | Where-Object { $_.text -eq 'h9-gui' }).Count) -eq 1)
  M 'Shutdown' @()

  # ---- H10: Save As. Drawing1.dwg (chua luu, RAM) -> duong dan A -> duong dan B
  $hd = @{ n = 'Drawing1.dwg' }
  $nf0 = @(Get-ChildItem $histDir -Filter *.jsonl -ErrorAction SilentlyContinue).Count
  $ui = NewUi $hd; Reset
  SendWait 'sa-1'
  Check 'H10: Drawing1.dwg (chua luu) khong ghi dia' (@(Get-ChildItem $histDir -Filter *.jsonl -ErrorAction SilentlyContinue).Count -eq $nf0)
  $pa = NewDoc; $hd.n = $pa
  SendWait 'sa-2'
  $ra = @(HRecs $pa)
  Check 'H10: luot dau co duong dan that -> ghi dom RAM vao tep A (u sa-1 + sa-2 + s sid)' ((@($ra | Where-Object { $_.t -eq 'u' }).Count -eq 2) -and (@($ra | Where-Object { $_.t -eq 'a' }).Count -ge 1) -and (HLast $pa 's').sid -eq $fsid) ($ra | ConvertTo-Json -Compress)
  $pb = NewDoc; $hd.n = $pb
  SendWait 'sa-3'
  $sa = HLast $pa 's'
  Check 'H10: tep A ket thuc bang s:null r:saveas (cuoi tep la u sa-2/a, s saveas la s cuoi)' ($null -eq $sa.sid -and $sa.r -eq 'saveas') ($sa | ConvertTo-Json -Compress)
  $rb = @(HRecs $pb)
  Check 'H10: tep B co ban ghi cu (sa-1, sa-2) + s:<sid> cuoi + u sa-3' ((@($rb | Where-Object { $_.t -eq 'u' }).Count -eq 3) -and (HLast $pb 's').sid -eq $fsid -and @($rb | Where-Object { $_.t -eq 's' -and $_.r -eq 'saveas' }).Count -eq 1) ($rb | ConvertTo-Json -Compress)
  Check 'H10: phien van la phien hien tai trong RAM' ((Sid) -eq $fsid)
  M 'Shutdown' @()
  $hA = @{ n = $pa }
  $ui = NewUi $hA
  Check 'H10: UI moi mo ban goc A: khong nap sid (khong resume)' ($null -eq (Sid))
  Reset; SendWait 'sa-A'
  Check 'H10: ban goc A khong --resume' ((LogL) -contains 'RESUME|none')
  M 'Shutdown' @()
  $hB = @{ n = $pb }
  $ui = NewUi $hB
  Check 'H10: UI moi mo B nap sid' ((Sid) -eq $fsid)
  M 'Shutdown' @()

  # H10b: tep dich dang bi giu (tay ghi khac) -> UI chi doc, phien trong RAM, khong nem (N3)
  $hb = @{ n = (NewDoc) }
  $ui = NewUi $hb; Reset
  SendWait 'sb-1'
  $pb2 = NewDoc
  New-Item -ItemType Directory -Force $histDir | Out-Null
  $holder = New-Object IO.FileStream((HFile $pb2), [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::Read)
  try {
    $hb.n = $pb2
    $errs = $null
    try { SendWait 'sb-2' } catch { $errs = $_.Exception.Message }
    Check 'H10b: Save As sang tep dang bi giu khong nem' ($null -eq $errs) $errs
    Check 'H10b: ghi chu chi doc, phien van trong RAM, luot chay binh thuong' (((AllChat) -like '*Không ghi được lịch sử*') -and (Sid) -eq $fsid -and (F 'status').Text -like 'Xong*') ((F 'status').Text)
    Check 'H10b: tep dich khong bi ghi (do tay ghi khac giu, dai 0)' ((Get-Item (HFile $pb2)).Length -eq 0)
    SendWait 'sb-3'
    Check 'H10b: luot sau van chay, van khong ghi' ((F 'status').Text -like 'Xong*' -and (Get-Item (HFile $pb2)).Length -eq 0)
  } finally { $holder.Dispose() }
  M 'Shutdown' @()

  # ============================ LICH SU: LO B3 (D11 mat phien, I4, D12 trich tin cu, D7 agy-keep, S5) ============================
  # Stub: FakeClaude/FakeCodex "noresume", FakeAgy "loadempty" / "loadfail", nhat ky RECAP|co|khong. KHONG tu gui lai khi mat phien.
  $blkB3 = $prov.GetMethod('AgyWorkProblem', $bf, $null, [Type[]]@([string]), $null).Invoke($null, @("$home1\agy-home\work"))
  $googleB3 = -not $blkB3
  if (-not $googleB3) { "SKIP cac ca Google cua lo B3: $blkB3" }
  function MkHist($brain, $exe) {
    SetBrain $brain $exe; Scen 'ok'; if ($brain -eq 'gemini') { Scen 'text' }
    $h = @{ n = (NewDoc) }
    $script:ui = NewUi $h
    Reset
    SendWait ('mk-' + $brain)
    M 'Shutdown' @()
    $h
  }
  function LostCheck($tag, $h, $typed, $sidWant) {
    # lan Gui dau tren UI moi: phien cu mat -> KHONG tu gui lai, chu ve o nhap, tep ve hang cho, ghi chu mo, khong do, nhan "Mat phien", tep co s:null + x:mat_phien
    $r = @(HRecs $h.n)
    Check "$tag : khong do (khong dong 'Lỗi')" ((AllChat) -notlike '*Lỗi*') (AllChat)
    Check "$tag : ghi chu mo 'Khong mo lai duoc cuoc tro chuyen cu'" ((AllChat) -like '*Không mở lại được cuộc trò chuyện cũ*Bấm Gửi để hỏi lại*') (AllChat)
    Check "$tag : chu da go tra ve o nhap" ((F 'input').Text -eq $typed) ((F 'input').Text)
    Check "$tag : tep dinh kem tra ve hang cho" ((F 'pending').Count -eq 1) ((F 'pending').Count)
    Check "$tag : nhan 'Mat phien', het turn" ((F 'status').Text -like 'Mất phiên*' -and $null -eq (F 'turn')) ((F 'status').Text)
    $sl = HLast $h.n 's'
    Check "$tag : tep co s:null (r mat|load)" ($null -eq $sl.sid -and ($sl.r -eq 'mat' -or $sl.r -eq 'load')) ($sl | ConvertTo-Json -Compress)
    Check "$tag : tep co x:mat_phien" (@($r | Where-Object { $_.t -eq 'x' -and $_.s -eq 'mat_phien' }).Count -eq 1)
    Check "$tag : sessionId bo, recapPending bat" ($null -eq (Sid) -and (F 'recapPending') -eq $true)
  }
  $png3 = $png
  function AddPng { M 'AddFiles' @(, [string[]]@($png3)); WaitFor { (F 'loading').Count -eq 0 } 30 }

  # ---- H2 Claude: --resume id la -> 1 dong result/error_during_execution, khong init
  $hc = MkHist 'claude' $fk
  $ui = NewUi $hc
  Check 'H2 claude: nap sid tu dia' ((Sid) -eq $fsid -and (F 'sidFromDisk') -eq $true)
  Reset; Scen 'noresume'; AddPng
  SendWait 'cau-moi-claude'
  Check 'H2 claude: da spawn voi --resume dung 1 lan, KHONG tu gui lai (1 tien trinh, 1 PROMPT)' ((LogL) -contains "RESUME|$fsid" -and @(Pids).Count -eq 1 -and @(LogL | Where-Object { $_ -like 'PROMPT|*' }).Count -eq 1) ((LogL) -join ' ')
  LostCheck 'H2 claude' $hc 'cau-moi-claude' $fsid
  Reset; Scen 'ok'
  M 'Send' @('cau-moi-claude'); WaitFor { $null -eq (F 'turn') } 30
  Check 'H2 claude: bam Gui lai -> phien MOI (RESUME|none) kem trich (RECAP|co)' ((LogL) -contains 'RESUME|none' -and (LogL) -contains 'RECAP|co') ((LogL) -join ' ')
  Check 'H2 claude: ghi chu "Da gui kem trich N tin cu" + recapPending tat sau init' ((AllChat) -like '*Đã gửi kèm trích * tin cũ cho AI*' -and (F 'recapPending') -eq $false) (AllChat)
  Check 'H2 claude: trich KHONG hien trong chat va KHONG vao lich su (u la chu da go)' ((AllChat) -notlike '*lich_su_cu*' -and ((FRaw $hc.n) -notmatch 'lich_su_cu') -and (HLast $hc.n 'u').text -eq 'cau-moi-claude')
  M 'Shutdown' @()

  # ---- H2 Codex: resume id la -> stdout rong, thoat 1
  $hx = MkHist 'codex' $fc
  $ui = NewUi $hx
  Reset; Scen 'noresume'; AddPng
  SendWait 'cau-moi-codex'
  Check 'H2 codex: exec resume dung 1 lan, KHONG tu gui lai' (@(LogL | Where-Object { $_ -like 'ARGS|*' }).Count -eq 1 -and ((LogL | Where-Object { $_ -like 'ARGS|*' }) -like '*resume*')) ((LogL) -join ' ')
  LostCheck 'H2 codex' $hx 'cau-moi-codex' $null
  Check 'a: noresume that (stderr co "no rollout found") KHONG them dong "Codex bao"' ((AllChat) -notlike '*Codex báo*') (AllChat)
  Reset; Scen 'ok'
  M 'Send' @('cau-moi-codex'); WaitFor { $null -eq (F 'turn') } 30
  Check 'H2 codex: gui lai -> exec moi khong resume, kem trich (RECAP|co)' ((((LogL | Where-Object { $_ -like 'ARGS|*' }) -join ' ') -notlike '*resume*') -and (LogL) -contains 'RECAP|co') ((LogL) -join ' ')
  M 'Shutdown' @()

  # ---- OnDone isErr -> x:loi (codex quota)
  $he = MkHist 'codex' $fc
  $ui = NewUi $he
  Reset; Scen 'quota'; SendWait 'gioi-han'
  Check 'x:loi: luot loi (result is_error) ghi x:loi vao tep' (@(HRecs $he.n | Where-Object { $_.t -eq 'x' -and $_.s -eq 'loi' }).Count -ge 1) ((HRecs $he.n | ForEach-Object { $_.t + ':' + $_.s }) -join ',')
  M 'Shutdown' @()

  # ---- H11: Gui de tren phien khoi phuc -> khong "Mat phien" (Abort=superseded thoat truoc xu ly mat phien)
  $hs = MkHist 'codex' $fc
  $ui = NewUi $hs
  Reset; Scen 'silent'
  M 'Send' @('de-1'); WaitFor { @(Pids).Count -ge 1 } 20
  Scen 'ok'
  SendWait 'de-2'
  Check 'H11: gui de len phien khoi phuc: KHONG "Mat phien", khong ghi chu mat phien, khong x:mat_phien' ((AllChat) -notlike '*Không mở lại được*' -and (F 'status').Text -notlike 'Mất phiên*' -and @(HRecs $hs.n | Where-Object { $_.x -eq 'mat_phien' -or $_.s -eq 'mat_phien' }).Count -eq 0) ((F 'status').Text)
  Check 'H11: luot sau van resume dung thread (codex ok (resume))' ((AllChat) -like '*codex ok (resume)*')
  M 'Shutdown' @()

  # ---- tiep tuc B2: trich cho H5 / H6, khong trich sau Moi / o ban chi doc
  SetBrain 'codex' $fc; Reset
  $d5 = @{ n = (NewDoc) }
  $ui = NewUi $d5; SendWait 'tr-mot'; M 'Shutdown' @()
  SetBrain 'claude' $fk; Reset
  $ui = NewUi $d5
  Check 'H5 (B3): khac provider -> recapPending bat, ghi chu co "kem trich tin cu"' ((F 'recapPending') -eq $true -and (AllChat) -like '*kèm trích tin cũ*') (AllChat)
  Reset; SendWait 'tr-hai'
  Check 'H5 (B3): luot dau cua phien Claude moi kem trich (RECAP|co), khong --resume' ((LogL) -contains 'RECAP|co' -and (LogL) -contains 'RESUME|none')
  Reset; SendWait 'tr-ba'
  Check 'H5 (B3): luot thu hai (phien da co) KHONG kem trich nua' ((LogL) -contains 'RECAP|khong' -and (F 'recapPending') -eq $false)
  M 'Shutdown' @()
  # Moi: khong bao gio trich
  SetBrain 'claude' $fk; Reset
  $d7 = @{ n = (NewDoc) }
  $ui = NewUi $d7; SendWait 'mo-1'
  M 'NewChat' @()
  Check 'H7 (B3): sau Moi recapPending = false' ((F 'recapPending') -eq $false)
  Reset; SendWait 'mo-2'
  Check 'H7 (B3): luot sau Moi KHONG kem trich' ((LogL) -contains 'RECAP|khong')
  M 'Shutdown' @()
  # doi provider giua chung (combo that): lan ke kem trich; ban chi doc khong trich
  SetBrain 'codex' $fc; Reset
  $d6 = @{ n = (NewDoc) }
  $ui = NewUi $d6; SendWait 'dp-1'
  (F 'provider').SelectedIndex = 0
  $t.GetField('ExeOverride', $bf).SetValue($null, $fk)
  Check 'H6 (B3): doi provider -> recapPending, ghi chu "kem trich tin cu"' ((F 'recapPending') -eq $true -and (AllChat) -like '*Đã chuyển sang Claude: AI bắt đầu phiên mới, kèm trích tin cũ*') (AllChat)
  Reset; SendWait 'dp-2'
  Check 'H6 (B3): luot ke kem trich (RECAP|co)' ((LogL) -contains 'RECAP|co' -and (AllChat) -like '*Đã gửi kèm trích * tin cũ*')
  M 'Shutdown' @()
  # perf: recap_ch la SO ky tu, khong chu
  Start-Sleep -Milliseconds 800
  $perf3 = Get-Content "$home1\logs\perf.jsonl" -Raw -ErrorAction SilentlyContinue
  Check 'perf.jsonl: co "recap_ch":<so> (chi so dem, khong chu trich)' ($perf3 -match '"recap_ch":[1-9]\d*' -and $perf3 -notmatch 'tr-mot|dp-1|Người dùng \(cũ\)')


  # ---- d1: Codex mat phien CHI khi thoat ma != 0, 0 su kien, khong do CHINH MINH kill
  $hd1 = MkHist 'codex' $fc
  $ui = NewUi $hd1
  Reset; Scen 'ok'
  M 'AddFiles' @(, [string[]]@("$Fx\doc.pdf")); WaitFor { (F 'loading').Count -eq 0 } 30
  $pd = @((F 'pending'))[0]; $pd.Data = '###khong-phai-base64###'
  SendWait 'd1-tu-kill'
  Check 'd1: writer tu ghi loi + tu kill (CopyPdfs nem) tren luot RESUME KHONG phai mat phien: co dong do "Loi", khong "Mat phien", khong x:mat_phien, giu sid' (((AllChat) -like '*Lỗi*') -and (F 'status').Text -notlike 'Mất phiên*' -and $null -ne (Sid) -and @(HRecs $hd1.n | Where-Object { $_.s -eq 'mat_phien' }).Count -eq 0) ((F 'status').Text + ' | ' + (AllChat))
  M 'Shutdown' @()

  # ---- a (architect): mat phien ma stderr KHAC "no rollout found" -> them 1 dong do
  $ha = MkHist 'codex' $fc
  $ui = NewUi $ha
  Reset; Scen 'exit1'
  SendWait 'a-stderr-la'
  Check 'a: Codex resume thoat 1, stderr "X" (khong phai no rollout found) -> mat phien + them dong do "Codex bao: X"' ((AllChat) -like '*Codex báo: X*' -and (F 'status').Text -like 'Mất phiên*' -and $null -eq (Sid)) ((F 'status').Text + ' | ' + (AllChat))
  M 'Shutdown' @()

  # ---- c1: co RAM histConvViol: Violation cua ban CHI DOC (viol khong vao tep) van chan trich sau khi doi provider
  $hv = MkHist 'codex' $fc
  $u1 = NewUi $hv; $ui = $u1; Reset; SendWait 'c1-a'
  $u2 = NewUi $hv; $ui = $u2; Reset; Scen 'violation'; SendWait 'c1-b'
  Check 'c1: viol cua UI chi doc KHONG co trong tep (lot loi ghi), nhung co RAM histConvViol bat' (@(HRecs $hv.n | Where-Object { $_.r -eq 'viol' }).Count -eq 0 -and (F 'histConvViol') -eq $true)
  (F 'provider').SelectedIndex = 0
  $t.GetField('ExeOverride', $bf).SetValue($null, $fk); Reset; Scen 'ok'
  SendWait 'c1-c'
  Check 'c1: sau Violation, doi provider KHONG kem trich (RECAP|khong) du tep khong co viol' ((LogL) -contains 'RECAP|khong' -and (LogL) -notcontains 'RECAP|co') ((LogL) -join ' ')
  M 'NewChat' @()
  Check 'c1: Moi xoa co histConvViol' ((F 'histConvViol') -eq $false)
  $ui = $u2; M 'Shutdown' @(); $ui = $u1; M 'Shutdown' @()

  # ---- c1 (con sot, QC B4): Violation tu mot Live KHONG con la live (when() sai: khong phai live, Sid khac sessionId) VAN ghi s:null r:viol vao tep
  $hw = MkHist 'codex' $fc
  $ui = NewUi $hw; Reset
  $lt = $t.GetNestedType('Live', [Reflection.BindingFlags]'NonPublic,Public')
  $stale = [Activator]::CreateInstance($lt, $true)
  $lt.GetField('Provider').SetValue($stale, 'codex')
  M 'Violation' @($stale, 'tool', 'x', 'y')
  $vw = @(HRecs $hw.n | Where-Object { $_.t -eq 's' -and $_.r -eq 'viol' })
  Check 'c1: Violation cua Live da cu (when() sai) VAN ghi s:null r:viol (p codex) vao tep' ($vw.Count -eq 1 -and $null -eq $vw[0].sid -and $vw[0].p -eq 'codex') (($vw | ConvertTo-Json -Compress))
  Check 'c1: va co RAM histConvViol' ((F 'histConvViol') -eq $true)
  M 'Shutdown' @()

  # ---- e3: Moi chen vao giua sessionGate va HistAdd(s:sid) -> tep khong de phien da cat song lai
  if (-not ('HookHelper' -as [type])) {
    Add-Type -TypeDefinition 'using System; using System.Reflection; public static class HookHelper { public static void Install(Type t, object ui, string reason) { var f = t.GetField("TestAfterGate", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public); var m = t.GetMethod("SetSession", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); f.SetValue(null, (Action)(() => m.Invoke(ui, new object[] { null, null, reason, null }))); } }'
  }
  SetBrain 'claude' $fk; Scen 'ok'; Reset
  $he3 = @{ n = (NewDoc) }
  $ui = NewUi $he3
  [HookHelper]::Install($t, $ui, 'moi')
  SendWait 'e3-mot'
  Start-Sleep -Milliseconds 300; Pump
  $l3 = HLast $he3.n 's'
  Check 'e3: Moi chen giua gate va HistAdd -> s cuoi trong tep la s:null (phien da cat KHONG song lai)' ($null -eq $l3.sid) ($l3 | ConvertTo-Json -Compress)
  Check 'e3: sessionId trong RAM cung null' ($null -eq (Sid))
  M 'Shutdown' @()


  # ============================ LICH SU: LO B4 (S6 xoa lich su + transcript bo nao, D14 xem hoi thoai cu, AgyWipe) ============================
  function ConfirmSet($v) { $hooks.GetField('Confirm').SetValue($null, [int]$v) }
  function PF($path, $text = 'x') { New-Item -ItemType Directory -Force (Split-Path -Parent $path) | Out-Null; [IO.File]::WriteAllText($path, $text) }
  $cdir = Join-Path $home1 '.claude\projects\p1'
  $csess = Join-Path $home1 'codex-home\sessions\2026\12'
  $agyCli = Join-Path $home1 'agy-home\.gemini\antigravity-cli'
  function Rollout($sid) { Join-Path $csess ("rollout-2026-12-01T00-00-00-$sid.jsonl") }

  # ---- H7 (D14) + T1 / T2 (hotfix 3.3.2: bam "Quan ly" lam AutoCAD van; nut icon lich su): DI DUONG THAT (Page trong Window ngoai man hinh, RaiseEvent, khong goi method), chi xem
  $script:dErr = $null
  [Windows.Threading.Dispatcher]::CurrentDispatcher.add_UnhandledException({ param($s, $e) $script:dErr = $e.Exception; $e.Handled = $true })
  function HostWin { $w = New-Object Windows.Window -Property @{ Content = (F 'Page'); Left = -20000; Top = -20000; Width = 400; Height = 600; WindowStartupLocation = 'Manual'; ShowInTaskbar = $false; ShowActivated = $false }; $w.Show(); Pump; $w }
  function Fire($el, $ev) {   # chay dung duong that: RaiseEvent (ngoai le trong handler thoat ra day, giong vong lap thong diep cua AutoCAD)
    $a = if ($ev -eq [Windows.UIElement]::MouseLeftButtonUpEvent) { $x = New-Object Windows.Input.MouseButtonEventArgs([Windows.Input.Mouse]::PrimaryDevice, 0, [Windows.Input.MouseButton]::Left); $x.RoutedEvent = $ev; $x } else { New-Object Windows.RoutedEventArgs($ev) }
    try { $el.RaiseEvent($a); Pump; $null } catch { $_.Exception.ToString() }
  }
  function FO($n) { $f = $t.GetField($n, $bf); if ($f) { $f.GetValue($ui) } }   # field co the chua co (do): null thay vi nem

  SetBrain 'claude' $fk; Scen 'ok'; Reset
  $dv = @{ n = (NewDoc) }
  $ui = NewUi $dv
  $w = HostWin
  $t.GetField('modal', $bf).SetValue($ui, $true)   # harness khong co AutoCAD native: menu dong -> LeaveFocus -> Commands.SetKeepFocus se nem TypeInitializationException. modal = true -> LeaveNone (khong goi)
  ((F 'Page').FindName('SettingsSection')).IsExpanded = $true; Pump   # hang Skill nam trong muc Cai dat: phai mo thi "Quan ly" moi hien (nguoi dung bam duoc)
  SendWait 'xem-mot'
  # T2: nut icon HistBtn
  $hb = (F 'Page').FindName('HistBtn')
  Check 'T2: HistBtn ton tai, Style = IconBtn, glyph E81C, ToolTip "Hoi thoai cu"' ($null -ne $hb -and $hb.Style -eq (F 'Page').FindResource('IconBtn') -and $hb.Content -eq [string][char]0xE81C -and "$($hb.ToolTip)" -like '*Hội thoại cũ*')
  if ($hb) {
    $r = Fire $hb ([Windows.Controls.Primitives.ButtonBase]::ClickEvent)
    $om = FO 'oldMenu'
    Check 'T2: ban ve da luu, chua co hoi thoai cu -> khong loi, Note "Chua co hoi thoai cu", khong mo menu' ($null -eq $r -and $null -eq $script:dErr -and (AllChat) -like '*Chưa có hội thoại cũ*' -and ($null -eq $om -or -not $om.IsOpen)) "$r | $(AllChat)"
  }
  M 'NewChat' @()
  SendWait 'xem-hai'
  # T1: bam "Quan ly" bang RaiseEvent(MouseLeftButtonUp) tren SkillManage
  $mo = (F 'Page').FindName('MenuOldChats')
  $manage = (F 'Page').FindName('SkillManage')
  $r = Fire $manage ([Windows.UIElement]::MouseLeftButtonUpEvent)
  Check 'T1: bam "Quan ly" (MouseLeftButtonUp that) khong nem ngoai le (dung cau Separator neu do) va Dispatcher khong thay loi' ($null -eq $r -and $null -eq $script:dErr) ("$r | $script:dErr")
  Check 'T1: SkillMenu mo (IsOpen)' ((F 'skillMenu').IsOpen)
  function CB($m) { $r = $m.CustomPopupPlacementCallback.Invoke((New-Object Windows.Size 300, 100), (New-Object Windows.Size 80, 20), (New-Object Windows.Point 0, 0)); "$($r[0].Point.X),$($r[0].Point.Y)" }   # callback neo menu: popup 300x100, nut 80x20
  Check 'UI-1: SkillMenu (Quan ly, o tren palette) gan vao SkillManage, Placement = Custom, callback canh mep PHAI nut va mo XUONG (-220,20), MaxWidth <= be rong palette' (((F 'skillMenu').PlacementTarget -eq $manage) -and (F 'skillMenu').Placement -eq [Windows.Controls.Primitives.PlacementMode]::Custom -and (CB (F 'skillMenu')) -eq '-220,20' -and (F 'skillMenu').MaxWidth -le (F 'Page').ActualWidth) ("target=" + (F 'skillMenu').PlacementTarget + " placement=" + (F 'skillMenu').Placement + " cb=" + (CB (F 'skillMenu')) + " maxw=" + (F 'skillMenu').MaxWidth)
  Check 'T1: co hoi thoai cu -> muc "Hoi thoai cu" bat (IsEnabled), khong co muc con' ($mo.IsEnabled -and $mo.Items.Count -eq 0)
  Check 'T1: khong co dong "Loi palette" trong chat (Guard khong nuot loi that: thieu sua goc thi van DO)' ((AllChat) -notlike '*Lỗi palette*') (AllChat)
  $ol = @(M 'OldConvs' @())
  Check 'D14: OldConvs = 1 hoi thoai (c=1) tru hoi thoai hien tai, nhan "dd/MM HH:mm · <u dau> · N tin"' ($ol.Count -eq 1 -and $ol[0].Key -eq 1 -and $ol[0].Value -match '^\d\d/\d\d \d\d:\d\d · xem-mot · \d+ tin$') (($ol | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ';')
  $r = Fire $mo ([Windows.Controls.MenuItem]::ClickEvent)
  WaitFor { $o = FO 'oldMenu'; $o -and $o.IsOpen } 3
  $om = FO 'oldMenu'
  Check 'T1: bam "Hoi thoai cu..." -> oldMenu (ContextMenu phang) mo, 1 muc, tieu de khop dinh dang D14' ($null -eq $r -and $om -and $om.IsOpen -and $om.Items.Count -eq 1 -and (Txt $om.Items[0].Header) -match '^\d\d/\d\d \d\d:\d\d · xem-mot · \d+ tin$') ("$r | " + $(if ($om) { "open=$($om.IsOpen) n=$($om.Items.Count)" } else { 'oldMenu=null' }))
  Check 'UI-1: oldMenu mo tu muc "Hoi thoai cu" cua Quan ly: PlacementTarget = SkillManage, Placement = Custom, callback -> -220,20 (mo xuong), MaxWidth <= be rong palette' ($om -and $om.PlacementTarget -eq $manage -and $om.Placement -eq [Windows.Controls.Primitives.PlacementMode]::Custom -and (CB $om) -eq '-220,20' -and $om.MaxWidth -le (F 'Page').ActualWidth) $(if ($om) { "target=$($om.PlacementTarget) placement=$($om.Placement) cb=$(CB $om)" })
  $sid0 = Sid; $conv0 = F 'histConv'; $len0 = FLen $dv.n; $pr0 = @(LogL | Where-Object { $_ -like 'PROMPT|*' }).Count; $n0 = @(HRecs $dv.n).Count
  $d0 = Dim07
  if ($om -and $om.Items.Count -gt 0) { $r = Fire $om.Items[0] ([Windows.Controls.MenuItem]::ClickEvent) }
  $cv = AllChat
  Check 'D14: khoi chi xem: dong dau, noi dung hoi thoai 1 (xem-mot + tra loi), dong "Het"' ($cv -like '*Hội thoại cũ * (chỉ xem, AI không nhận)*' -and $cv -like '*xem-mot*' -and $cv -like '*claude ok*' -and $cv -like '*— Hết —*') $cv
  Check 'D14: ban ghi mo (Opacity 0.7)' ((Dim07) -gt $d0)
  Check 'D14: KHONG doi sessionId / histConv, KHONG ghi tep, KHONG gui gi cho AI (PROMPT khong tang)' ((Sid) -eq $sid0 -and (F 'histConv') -eq $conv0 -and (FLen $dv.n) -eq $len0 -and @(HRecs $dv.n).Count -eq $n0 -and @(LogL | Where-Object { $_ -like 'PROMPT|*' }).Count -eq $pr0)
  $kinds = @((F 'log').Children | ForEach-Object { $_.GetType().Name } | Select-Object -Unique)
  Check 'D14: chi dung TextBox / TextBlock / Border (khong control nguy hiem)' (@($kinds | Where-Object { $_ -notin @('TextBox', 'TextBlock', 'Border') }).Count -eq 0) ($kinds -join ',')
  if ($om) { $om.IsOpen = $false }; (F 'skillMenu').IsOpen = $false; Pump
  # T2: co 1 hoi thoai cu -> bam nut icon mo menu duoi nut
  if ($hb) {
    $r = Fire $hb ([Windows.Controls.Primitives.ButtonBase]::ClickEvent)
    $om2 = FO 'oldMenu'
    Check 'T2: co hoi thoai cu -> bam nut icon: oldMenu mo, 1 muc, PlacementTarget = HistBtn' ($null -eq $r -and $om2 -and $om2.IsOpen -and $om2.Items.Count -eq 1 -and $om2.PlacementTarget -eq $hb) ("$r | " + $(if ($om2) { "open=$($om2.IsOpen) n=$($om2.Items.Count)" } else { 'oldMenu=null' }))
    Check 'UI-1: oldMenu mo tu HistBtn (hang nut duoi palette): Placement = Custom, PlacementTarget = HistBtn, callback canh mep PHAI nut va mo LEN (popup 300x100, nut 80x20 -> -220,-100), MaxWidth <= be rong palette' ($om2 -and $om2.PlacementTarget -eq $hb -and $om2.Placement -eq [Windows.Controls.Primitives.PlacementMode]::Custom -and (CB $om2) -eq '-220,-100' -and $om2.MaxWidth -le (F 'Page').ActualWidth) $(if ($om2) { "placement=$($om2.Placement) cb=$(CB $om2) maxw=$($om2.MaxWidth) page=$((F 'Page').ActualWidth)" })
    Check 'UI-1: muc hoi thoai cu dung TextTrimming = CharacterEllipsis + ToolTip day du (chu dai khong noi rong menu)' ($om2 -and $om2.Items.Count -gt 0 -and $om2.Items[0].Header.TextTrimming -eq [Windows.TextTrimming]::CharacterEllipsis -and $om2.Items[0].Header.ToolTip -eq $om2.Items[0].Header.Text)
    if ($om2) { $om2.IsOpen = $false }; Pump
  }
  # T2: ban ve chua luu (Drawing1.dwg, khong rooted -> History.Key null)
  $wu = @{ n = 'Drawing1.dwg' }
  $uiK = $ui; $ui = NewUi $wu
  $hbu = (F 'Page').FindName('HistBtn')
  if ($hbu) { $r = Fire $hbu ([Windows.Controls.Primitives.ButtonBase]::ClickEvent) } else { $r = 'khong co HistBtn' }
  Check 'T2: ban ve chua luu -> Note "Ban ve chua luu", khong loi' ($null -eq $r -and (AllChat) -like '*Bản vẽ chưa lưu*') "$r | $(AllChat)"
  M 'Shutdown' @()
  $ui = $uiK
  # T3: palette hep (cua so 260 px): khong nut nao o hang nut (Moi / Dung / Gui / Lich su) bi bop. NewBtn la nut icon (dau +, E710), khong con chu "Moi"
  $w.Width = 260; $w.UpdateLayout(); (F 'Page').UpdateLayout(); Pump
  $pg = F 'Page'
  $nb = $pg.FindName('NewBtn')
  Check 'T3: NewBtn la nut icon: Style = IconBtn, glyph E710, ToolTip "Hoi thoai moi"' ($null -ne $nb -and $nb.Style -eq $pg.FindResource('IconBtn') -and $nb.Content -eq [string][char]0xE710 -and "$($nb.ToolTip)" -like '*Hội thoại mới*')
  $aw = @('NewBtn', 'StopBtn', 'SendBtn', 'HistBtn') | ForEach-Object { $b = $pg.FindName($_); "$_=" + $(if ($b) { [math]::Round($b.ActualWidth, 1) } else { 'null' }) }
  Write-Host ('T3 ActualWidth (cua so 260 px, Page ' + [math]::Round($pg.ActualWidth, 1) + '): ' + ($aw -join ' '))
  # ActualWidth mot minh khong du: DockPanel khong co hep nut (MinWidth 60 giu DesiredSize) ma XEP CHONG len nhau khi het cho. Nen do them vi tri: hang nut phai nam gon trong DockPanel, khong nut nao de len nut khac
  $dock = $pg.FindName('SendBtn').Parent
  $rects = @('AttachBtn', 'CaptureBtn', 'HistBtn', 'NewBtn', 'StopBtn', 'SendBtn') | ForEach-Object { $b = $pg.FindName($_); $p0 = $b.TransformToAncestor($dock).Transform((New-Object Windows.Point 0, 0)); [pscustomobject]@{ n = $_; x = [math]::Round($p0.X, 1); w = [math]::Round($b.ActualWidth, 1) } }
  $rs = @($rects | Sort-Object x)
  $ov = 0; for ($i = 1; $i -lt $rs.Count; $i++) { $d = ($rs[$i - 1].x + $rs[$i - 1].w) - $rs[$i].x; if ($d -gt $ov) { $ov = $d } }
  $over = [math]::Round(($rs[-1].x + $rs[-1].w) - $dock.ActualWidth, 1)
  Write-Host ('T3 vi tri (DockPanel ' + [math]::Round($dock.ActualWidth, 1) + ' px): ' + (($rects | ForEach-Object { "$($_.n)@$($_.x)+$($_.w)" }) -join ' ') + ' | chong len nhau toi da ' + [math]::Round($ov, 1) + ' px; tran phai ' + $over + ' px')
  Check 'T3: o 260 px cac nut khong de len nhau (chong <= 0.5 px) va khong tran ra ngoai DockPanel (<= 0.5 px)' ($ov -le 0.5 -and $over -le 0.5) (($rects | ForEach-Object { "$($_.n)@$($_.x)+$($_.w)" }) -join ' ')
  Check 'UI-2: thu tu trai -> phai o 260 px: Attach, Capture, Hist, New (nhom icon ben trai) roi Stop, Send; NewBtn khong con Dock phai' ((($rs | ForEach-Object { $_.n }) -join ',') -eq 'AttachBtn,CaptureBtn,HistBtn,NewBtn,StopBtn,SendBtn' -and [Windows.Controls.DockPanel]::GetDock($nb) -eq [Windows.Controls.Dock]::Left) (($rs | ForEach-Object { "$($_.n)@$($_.x)" }) -join ' ')
  Check 'T3: o 260 px ActualWidth cua NewBtn / StopBtn / SendBtn / HistBtn deu >= 20 (khong nut nao bi bop)' (@(@('NewBtn', 'StopBtn', 'SendBtn', 'HistBtn') | Where-Object { $b = $pg.FindName($_); $null -eq $b -or $b.ActualWidth -lt 20 }).Count -eq 0) ($aw -join ' ')
  Check 'T2: Dispatcher khong thay ngoai le nao suot khoi T1 / T2' ($null -eq $script:dErr) "$script:dErr"

  # ---- UI-3: hang 3 nut (Gui lai / Sua / Sao chep) duoi tin nhan user, trong cung khoi; tin song VA tin khoi phuc tu lich su. Di duong that (RaiseEvent Click)
  function Btns($x) { $o = @(); if ($x -is [Windows.Controls.Button]) { $o += $x }; if ($x -is [Windows.DependencyObject]) { foreach ($c in [Windows.LogicalTreeHelper]::GetChildren($x)) { $o += Btns $c } }; $o }
  function MsgBtns($name) { @(Btns (F 'log') | Where-Object { $_.Name -eq $name }) }
  $Click = [Windows.Controls.Primitives.ButtonBase]::ClickEvent
  $rb = @(MsgBtns 'MsgRetry'); $eb = @(MsgBtns 'MsgEdit'); $cb = @(MsgBtns 'MsgCopy')
  Check 'UI-3: moi tin user SONG co du 3 nut (Gui lai chi o tin song; tin khoi phuc cua khoi xem cu chi co Sua + Sao chep)' ($rb.Count -ge 1 -and $eb.Count -ge $rb.Count -and $cb.Count -eq $eb.Count) ("retry=$($rb.Count) edit=$($eb.Count) copy=$($cb.Count)")
  if ($rb.Count -ge 1) {
    Check 'UI-3: glyph E72C / E70F / E8C8, tooltip "Gui lai" / "Sua roi gui lai" / "Sao chep"' (($rb[0].Content -eq [string][char]0xE72C) -and ($rb[0].Parent.Children[1].Content -eq [string][char]0xE70F) -and ($rb[0].Parent.Children[2].Content -eq [string][char]0xE8C8) -and $rb[0].ToolTip -eq 'Gửi lại' -and $rb[0].Parent.Children[1].ToolTip -eq 'Sửa rồi gửi lại' -and $rb[0].Parent.Children[2].ToolTip -eq 'Sao chép')
    $row = $rb[0].Parent; $blk = $row.Parent.Parent; $txt0 = ((Txt $row.Parent.Children[0]) -join ''); $eb0 = $row.Children[1]; $cb0 = $row.Children[2]   # chu cua khoi tin user dau tien trong log
    Check 'UI-3: hang nut nam TRONG khoi tin user (Border), duoi chu, can phai' ($blk -is [Windows.Controls.Border] -and $row.HorizontalAlignment -eq [Windows.HorizontalAlignment]::Right -and $row.Parent.Children.IndexOf($row) -eq ($row.Parent.Children.Count - 1) -and $txt0 -ne '')
    # Sao chep
    try { [Windows.Clipboard]::SetText('truoc-khi-bam') } catch { }
    $r = Fire $cb0 $Click
    $clip = try { [Windows.Clipboard]::GetText() } catch { "ERR $_" }
    Check 'UI-3: Sao chep: clipboard = chu cua tin nhan (khong kem tep)' ($null -eq $r -and $clip -eq $txt0) "$r | $clip | $txt0"
    # Sua: dien vao o nhap, KHONG gui
    $in = (F 'input'); $in.Text = 'ban-nhap-do'
    $pr1 = @(LogL | Where-Object { $_ -like 'PROMPT|*' }).Count
    $r = Fire $eb0 $Click
    Check 'UI-3: Sua: o nhap = chu cu, con tro cuoi, KHONG gui (khong co PROMPT moi, khong co luot)' ($null -eq $r -and $in.Text -eq $txt0 -and $in.CaretIndex -eq $txt0.Length -and @(LogL | Where-Object { $_ -like 'PROMPT|*' }).Count -eq $pr1 -and $null -eq (F 'turn')) "$r | $($in.Text)"
    $in.Clear(); Pump; $ns0 = (F 'suggestions').Children.Count
    $null = Fire $eb0 $Click
    Check 'UI-3: Sua dat co filling: danh sach goi y khong bi loc theo tin nhan (so dong khong doi, > 0), filling tat lai' ($ns0 -gt 0 -and (F 'suggestions').Children.Count -eq $ns0 -and (F 'filling') -eq $false) ("truoc=$ns0 sau=$((F 'suggestions').Children.Count)")
    $in.Text = 'ban-nhap-do'
    # Gui lai: luot MOI, cung chu, chu dang soan van con
    $in.Text = 'ban-nhap-giu'
    $nb0 = @($rb).Count
    Reset; Scen 'ok'
    $r = Fire $rb[0] $Click
    WaitFor { $null -eq (F 'turn') } 30
    $L2 = LogL
    Check 'UI-3: Gui lai: dung 1 luot moi, cung chu, chu dang soan o o nhap con nguyen' ($null -eq $r -and @($L2 | Where-Object { $_ -like 'PROMPT|*' }).Count -ge 1 -and ((AllChat) -like "*$txt0*") -and $in.Text -eq 'ban-nhap-giu' -and @(MsgBtns 'MsgRetry').Count -ge 1) "$r | $($in.Text) | $($L2 -join ' ')"
    $in.Clear()
    # Khoi phuc tu lich su: UI moi cung ban ve -> tin cu co du 3 nut
    $uiR0 = $ui; $ui = NewUi $dv
    $rbR = @(MsgBtns 'MsgRetry'); $ebR = @(MsgBtns 'MsgEdit'); $cbR = @(MsgBtns 'MsgCopy')
    Check 'UI-3: tin khoi phuc duoi "Lich su lan truoc": CHI Sua + Sao chep (2 nut), KHONG co Gui lai' ((AllChat) -like '*Lịch sử lần trước*' -and $rbR.Count -eq 0 -and $ebR.Count -ge 1 -and $ebR.Count -eq $cbR.Count) ("retry=$($rbR.Count) edit=$($ebR.Count) copy=$($cbR.Count)")
    try { [Windows.Clipboard]::SetText('x') } catch { }
    if ($cbR.Count) { $null = Fire $cbR[0] $Click }
    Check 'UI-3: Sao chep tren tin khoi phuc: clipboard = chu da luu' (([Windows.Clipboard]::GetText()) -ne 'x' -and [Windows.Clipboard]::GetText() -eq (Txt (@(Btns (F 'log') | Where-Object { $_.Name -eq 'MsgCopy' })[0].Parent.Parent.Children[0]) -join '')) ([Windows.Clipboard]::GetText())
    M 'Shutdown' @(); $ui = $uiR0
    # Dang co luot chay: Gui lai bi mo (cung trang thai voi nut Dung); xong luot thi bat lai
    SetBrain 'codex' $fc; Scen 'sleep'; Reset
    M 'Send' @('lau-ui3'); WaitFor { @(Pids).Count -ge 1 } 20; Pump
    $rbs = @(MsgBtns 'MsgRetry')
    Check 'UI-3: dang chay luot: moi nut Gui lai bi mo (IsEnabled = false); Sua / Sao chep van bat' ($rbs.Count -ge 1 -and @($rbs | Where-Object { $_.IsEnabled }).Count -eq 0 -and @(MsgBtns 'MsgEdit' | Where-Object { -not $_.IsEnabled }).Count -eq 0) ("retry=$($rbs.Count) enabled=$(@($rbs | Where-Object { $_.IsEnabled }).Count)")
    $pidsN = @(Pids).Count
    $null = Fire $rbs[0] $Click
    Check 'UI-3: bam Gui lai khi dang chay: khong gui them (khong them tien trinh / luot)' (@(Pids).Count -eq $pidsN -and $null -ne (F 'turn')) ("pids=" + @(Pids).Count)
    M 'Stop' @($true, 'stopped'); WaitFor { $null -eq (F 'turn') } 10; Pump
    Check 'UI-3: het luot: Gui lai bat lai' (@(MsgBtns 'MsgRetry' | Where-Object { -not $_.IsEnabled }).Count -eq 0 -and $rbs[0].IsEnabled) ("enabled=" + $rbs[0].IsEnabled)
    SetBrain 'claude' $fk; Scen 'ok'
    # Bo cuc 260 px: hang nut khong de len nhau, khong tran ra ngoai khoi, thap (<= 18 px)
    $w.Width = 260; $w.UpdateLayout(); (F 'Page').UpdateLayout(); Pump
    $bt = @(MsgBtns 'MsgRetry')[0]; $rw = $bt.Parent; $bk = $rw.Parent.Parent
    $rc = @($rw.Children | ForEach-Object { $p0 = $_.TransformToAncestor($bk).Transform((New-Object Windows.Point 0, 0)); [pscustomobject]@{ x = [math]::Round($p0.X, 1); w = [math]::Round($_.ActualWidth, 1); h = [math]::Round($_.ActualHeight, 1) } })
    $ovl = 0; for ($i = 1; $i -lt $rc.Count; $i++) { $d = ($rc[$i - 1].x + $rc[$i - 1].w) - $rc[$i].x; if ($d -gt $ovl) { $ovl = $d } }
    $edge = [math]::Round(($rc[-1].x + $rc[-1].w) - $bk.ActualWidth, 1)
    Write-Host ('UI-3 260 px: khoi ' + [math]::Round($bk.ActualWidth, 1) + ' px, nut ' + (($rc | ForEach-Object { "$($_.x)+$($_.w)x$($_.h)" }) -join ' ') + ' | chong ' + $ovl + ' px; tran phai ' + $edge + ' px')
    Check 'UI-3: o 260 px hang nut khong de len nhau, khong tran ra ngoai khoi, nut >= 16 px rong, cao <= 18 px' ($rc.Count -eq 3 -and $ovl -le 0.5 -and $edge -le 0.5 -and $rc[0].x -ge 0 -and @($rc | Where-Object { $_.w -lt 16 -or $_.h -gt 18 }).Count -eq 0) (($rc | ForEach-Object { "$($_.x)+$($_.w)x$($_.h)" }) -join ' ')
  }
  Check 'UI-3: Dispatcher khong thay ngoai le nao' ($null -eq $script:dErr) "$script:dErr"
  $w.Content = $null; $w.Close()
  M 'Shutdown' @()

  # ---- H12: xoa lich su ban ve nay (xac nhan, tu choi khi dang chay, xoa phia bo nao dung kho)
  SetBrain 'claude' $fk; Scen 'ok'; Reset
  $dx = @{ n = (NewDoc) }
  $ui = NewUi $dx
  SendWait 'xoa-1'
  (F 'provider').SelectedIndex = 1
  $t.GetField('ExeOverride', $bf).SetValue($null, $fc); Reset
  SendWait 'xoa-2'
  $tx = (HLast $dx.n 's').sid
  Check 'H12 chuan bi: tep co s claude (fsid) + s codex' ((@(HRecs $dx.n | Where-Object { $_.t -eq 's' -and $_.p -eq 'claude' -and $_.sid -eq $fsid }).Count -ge 1) -and (HLast $dx.n 's').p -eq 'codex' -and $tx -match '^[0-9a-f]{8}-') $tx
  PF "$cdir\$fsid.jsonl"; PF "$cdir\$fsid\f.txt"; PF "$cdir\$tx.jsonl"        # $tx.jsonl = decoy: sid CODEX trong kho Claude
  PF (Rollout $tx); PF (Rollout $fsid)                                          # decoy: sid CLAUDE trong kho Codex
  $gc = [guid]::NewGuid().ToString(); PF "$agyCli\conversations\$gc.db"
  [IO.File]::WriteAllText((Join-Path $histDir 'agy-keep.txt'), "$gc`n")
  $dfile = HFile $dx.n
  # co luot dang chay -> tu choi
  Scen 'sleep'; Reset
  M 'Send' @('dang-chay'); WaitFor { @(Pids).Count -ge 1 } 20
  ConfirmSet 1
  M 'DeleteDrawingHistory' @()
  Check 'H12: co luot dang chay -> TU CHOI "Dang co luot chay", tep va transcript con nguyen' ((AllChat) -like '*Đang có lượt chạy, dừng rồi thử lại*' -and (Test-Path $dfile) -and (Test-Path "$cdir\$fsid.jsonl") -and (Test-Path (Rollout $tx))) (AllChat)
  M 'Stop' @($true, 'stopped'); Scen 'ok'
  # tu choi o hop xac nhan (No)
  ConfirmSet 0
  M 'DeleteDrawingHistory' @()
  Check 'H12: bam No o hop xac nhan -> khong xoa gi' ((Test-Path $dfile) -and (Test-Path "$cdir\$fsid.jsonl") -and (AllChat) -like '*Đã huỷ xoá lịch sử*')
  Check 'H12 (b4): tu choi / No -> du lieu agy (conversations\<gc>.db) con nguyen' (Test-Path "$agyCli\conversations\$gc.db")
  ConfirmSet 1
  $env:CLAUDE_CONFIG_DIR = Join-Path $tmp 'claude-elsewhere'      # b2: Claude luu ban ghi o cho khac
  M 'DeleteDrawingHistory' @()
  $env:CLAUDE_CONFIG_DIR = $null
  Check 'H12: Xoa lich su ban ve nay: tep lich su MAT' (-not (Test-Path $dfile))
  Check 'H12 (b4): xoa mot ban ve cung goi AgyWipe: conversations\<gc>.db cua agy MAT' (-not (Test-Path "$agyCli\conversations\$gc.db"))
  Check 'H12 (b2): CLAUDE_CONFIG_DIR co gia tri -> ghi chu "Claude luu ban ghi o cho khac"' ((AllChat) -like '*Claude lưu bản ghi ở chỗ khác (CLAUDE_CONFIG_DIR), palette không xoá được phần đó.*') (AllChat)
  Check 'H12: transcript Claude (fsid.jsonl + thu muc fsid\) va Codex (rollout-*-tx) BI XOA' ((-not (Test-Path "$cdir\$fsid.jsonl")) -and (-not (Test-Path "$cdir\$fsid")) -and (-not (Test-Path (Rollout $tx))))
  Check 'H12 (I5.5): chi kho dung p: decoy sid-codex trong .claude va sid-claude trong codex-home CON' ((Test-Path "$cdir\$tx.jsonl") -and (Test-Path (Rollout $fsid)))
  Check 'H12: man hinh Welcome + ghi chu "Da xoa lich su ban ve nay"; trang thai lich su ve ban dau (c=1)' ((AllChat) -like '*Chọn một gợi ý*' -and (AllChat) -like '*Đã xoá lịch sử bản vẽ này*' -and (F 'histConv') -eq 1 -and $null -eq (Sid)) (AllChat)
  SetBrain 'claude' $fk; Reset
  SendWait 'xoa-sau'
  Check 'H12: Gui tiep tao tep moi (c=1, 1 u), khong lan du lieu cu' ((Test-Path $dfile) -and @(HRecs $dx.n | Where-Object { $_.t -eq 'u' }).Count -eq 1 -and @(HRecs $dx.n | Where-Object { $_.t -eq 'c' }).Count -eq 1)

  # ---- H12: Xoa toan bo: moi tep <32 hex>.jsonl (tru tep dang dung o cua so khac), agy-keep.txt, AgyWipe, transcript
  Get-ChildItem $histDir -Filter "*.jsonl" | Where-Object { $_.Name -ne ((HKey $dx.n) + ".jsonl") } | Remove-Item -Force -ErrorAction SilentlyContinue   # tep lich su cua cac phan test truoc: bo di de dem N chinh xac
  $uiX = $ui                                                   # UI cua dx: con song, dang giu tay ghi tep dx
  $d2 = MkHist 'claude' $fk                                    # ban ve 2: tep dong (UI da Shutdown)
  PF "$cdir\$fsid.jsonl"
  SetBrain 'codex' $fc; Reset
  $d3 = @{ n = (NewDoc) }
  $u3 = NewUi $d3; $ui = $u3; Reset; SendWait 'busy-1'          # UI 3 khong dang ky o Commands.AllUis (harness) va GIU tay ghi -> "dang dung o AutoCAD khac"
  $t3 = (HLast $d3.n 's').sid
  PF (Rollout $t3)
  PF "$agyCli\conversations\$gc.db"; PF "$agyCli\brain\$gc\b"; PF "$agyCli\conversation_summaries.db"; PF "$agyCli\cache\conversation_metadata.json"; PF "$agyCli\log\acp-server-1.log"
  [IO.File]::WriteAllText((Join-Path $histDir 'agy-keep.txt'), "$gc`n")
  [IO.File]::WriteAllText((Join-Path $histDir 'notes.txt'), 'giu')
  Check 'H12 chuan bi: co tep dx, d2, d3' ((Test-Path (HFile $dx.n)) -and (Test-Path (HFile $d2.n)) -and (Test-Path (HFile $d3.n)))
  $ui = $uiX
  ConfirmSet 1
  M 'DeleteAllHistory' @()
  Check 'H12 (b2): khong co CLAUDE_CONFIG_DIR -> KHONG co ghi chu "Claude luu ban ghi o cho khac"' ((AllChat) -notlike '*CLAUDE_CONFIG_DIR*')
  $left = @(Get-ChildItem $histDir -Filter '*.jsonl' | ForEach-Object { $_.Name })
  Check 'H12: Xoa toan bo: chi con tep dang bi UI khac giu (d3); tep dx, d2 mat' ($left.Count -eq 1 -and (Test-Path (HFile $d3.n)) -and -not (Test-Path (HFile $dx.n)) -and -not (Test-Path (HFile $d2.n))) ($left -join ',')
  Check 'H12: bao "Da xoa N; M tep dang dung o AutoCAD khac" (N = 2, M = 1)' ((AllChat) -match 'Đã xoá 2; 1 tệp đang dùng ở AutoCAD khác') (AllChat)
  Check 'H12: transcript Claude fsid bi xoa; transcript Codex cua tep dang giu (t3) CON' ((-not (Test-Path "$cdir\$fsid.jsonl")) -and (Test-Path (Rollout $t3)))
  Check 'H12: agy-keep.txt sot bi xoa; tep ten khac (notes.txt) con' ((-not (Test-Path (Join-Path $histDir 'agy-keep.txt'))) -and (Test-Path (Join-Path $histDir 'notes.txt')))
  Check 'H12: AgyWipe: conversations / brain / tom tat / metadata / log cua agy bi xoa' ((-not (Test-Path "$agyCli\conversations\$gc.db")) -and (-not (Test-Path "$agyCli\brain\$gc")) -and (-not (Test-Path "$agyCli\conversation_summaries.db")) -and (-not (Test-Path "$agyCli\cache\conversation_metadata.json")) -and (-not (Test-Path "$agyCli\log\acp-server-1.log")))
  Check 'H12: UI goi: log bi xoa sach (Welcome) + trang thai lich su ve ban dau' ((F 'histConv') -eq 1 -and $null -eq (Sid))
  M 'Shutdown' @()
  $ui = $u3; M 'Shutdown' @()
  ConfirmSet 0
  if ($googleB3) {
  # ---- H1 Google (rev 3.2: D7 bo): khoi dong lai AutoCAD -> Google KHONG session/load; mo phien MOI kem trich tin cu
  SetBrain 'gemini' $fg; Scen 'text'; Reset
  $dg = @{ n = (NewDoc) }
  $ui = NewUi $dg
  SendWait 'g-mot'
  $gs = (HLast $dg.n 's').sid
  Check 'H1 google: s p=gemini + sid GUID (van ghi, vo hai)' ((HLast $dg.n 's').p -eq 'gemini' -and $gs -match '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$') $gs
  Check 'D7 bo: khong tao agy-keep.txt' (-not (Test-Path (Join-Path $histDir 'agy-keep.txt')))
  M 'Shutdown' @()
  $ui = NewUi $dg
  Check 'H1 google: UI moi hien lich su, KHONG nap sid (sessionId null, sidFromDisk false), bat recapPending, ghi chu D9' ((AllChat) -like '*Lịch sử lần trước*' -and (AllChat) -like '*google ok 1*' -and $null -eq (Sid) -and (F 'sidFromDisk') -eq $false -and (F 'recapPending') -eq $true -and (AllChat) -like '*Google bắt đầu phiên mới sau khi mở lại bản vẽ, kèm trích tin cũ*') (AllChat)
  Reset; Scen 'text'
  SendWait 'g-hai'
  $LG = LogL
  Check 'H1 google: luot ke session/new (NEW), KHONG session/load, RECAP|co' (@($LG | Where-Object { $_ -like 'NEW|*' }).Count -eq 1 -and @($LG | Where-Object { $_ -like 'LOAD|*' }).Count -eq 0 -and $LG -contains 'RECAP|co') ($LG -join ' ')
  Check 'H1 google: TRA-LOI-CU (phat lai cua agy) KHONG co trong chat' ((AllChat) -notlike '*TRA-LOI-CU*') (AllChat)
  M 'Shutdown' @()

  # ---- H3 Google: loadfail / loadempty voi sid TRONG RAM (UI khong tao lai) -> tu session/new nhu cu + trich o CHINH luot do
  foreach ($sc in 'loadfail', 'loadempty') {
    SetBrain 'gemini' $fg; Scen 'text'; Reset
    $h3 = @{ n = (NewDoc) }
    $ui = NewUi $h3
    SendWait 'r-mot'
    M 'KillLive' @(); Start-Sleep -Milliseconds 500
    Reset; Scen $sc
    $sc3 = $sc
    SendWait 'r-hai'
    $LG = LogL
    Check "H3 google $sc : sid RAM -> tu session/new (khong Mat phien), ghi chu mo 'da bat dau cuoc tro chuyen moi'" (@($LG | Where-Object { $_ -like 'NEW|*' }).Count -eq 1 -and ((AllChat) -like '*đã bắt đầu cuộc trò chuyện mới*') -and (F 'status').Text -like 'Xong*') ($LG -join ' ')
    Check "H3 google $sc : trich o chinh luot do (RECAP|co), khong dua u cua luot do vao trich" ($LG -contains 'RECAP|co' -and (AllChat) -like '*Đã gửi kèm trích * tin cũ*') ($LG -join ' ')
    Scen 'text'
    M 'Shutdown' @()
  }

  # ---- H4: Violation Google -> UI moi: NEW (khong LOAD), RECAP|khong
  SetBrain 'gemini' $fg; Scen 'text'; Reset
  $h4 = @{ n = (NewDoc) }
  $ui = NewUi $h4
  SendWait 'v-mot'
  $s4 = (HLast $h4.n 's').sid
  Reset; Scen 'violation_search'; SendWait 'v-hai'
  Check 'H4: Violation ghi s:null r:viol (Flush)' ((HLast $h4.n 's').r -eq 'viol' -and $null -eq (HLast $h4.n 's').sid) ((HLast $h4.n 's' | ConvertTo-Json -Compress))
  M 'KillLive' @(); M 'Shutdown' @()
  $ui = NewUi $h4
  Check 'H4: UI moi khong nap sid' ($null -eq (Sid))
  Reset; Scen 'text'; SendWait 'v-ba'
  $LG = LogL
  Check 'H4: UI moi: NEW, khong LOAD, RECAP|khong (hoi thoai co viol khong trich)' (@($LG | Where-Object { $_ -like 'NEW|*' }).Count -eq 1 -and @($LG | Where-Object { $_ -like 'LOAD|*' }).Count -eq 0 -and $LG -contains 'RECAP|khong') ($LG -join ' ')
  M 'Shutdown' @()

  # ---- ban chi doc (Google): khong kem trich
  SetBrain 'gemini' $fg; Scen 'text'; Reset
  $h8 = @{ n = (NewDoc) }
  $u1 = NewUi $h8; $ui = $u1; Reset; SendWait 'ro-1'
  $u2 = NewUi $h8; $ui = $u2; Reset; SendWait 'ro-2'
  Check 'H8 (B3): ban chi doc (Google): ghi chu + phien moi kem trich (D9 rev 3.2: Google luon mo phien moi)' ((AllChat) -like '*đang mở ở cửa sổ khác*' -and (LogL) -contains 'RECAP|co')
  $ui = $u2; M 'Shutdown' @(); $ui = $u1; M 'Shutdown' @()

  # ---- 3.3.2 (docs\spec-332-history-net.md 3.1): ban ve CHUA LUU -> RAM -> ghi dan khi co duong dan (Send / Shutdown / SaveComplete). OnSaved = phan viec cua OnSaveComplete
  # (harness khong dung duoc DatabaseIOEventArgs / Database that, khong co AutoCAD): chi kiem logic, khong kiem day dang ky su kien that
  $hrT = $asm.GetType('ClaudeCad.HRec', $true)
  function HAdd($type, $text) { $r = [Activator]::CreateInstance($hrT); $hrT.GetField('T').SetValue($r, $type); $hrT.GetField('Text').SetValue($r, $text); M 'HistAdd' @($r) | Out-Null }
  function PreFile($name) {   # tep co san: hoi thoai 1..2
    $ln = '{"t":"c","c":1,"ts":"2026-01-01T00:00:00Z"}', '{"t":"u","c":1,"ts":"2026-01-01T00:00:00Z","text":"cu-1"}', '{"t":"c","c":2,"ts":"2026-01-01T00:00:00Z"}', '{"t":"u","c":2,"ts":"2026-01-01T00:00:00Z","text":"cu-2"}'
    [IO.File]::WriteAllText((HFile $name), (($ln -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))
  }
  function OldIntact($name) { $r = @(HRecs $name); $r.Count -ge 4 -and $r[0].c -eq 1 -and $r[1].text -eq 'cu-1' -and $r[1].c -eq 1 -and $r[2].c -eq 2 -and $r[3].text -eq 'cu-2' -and $r[3].c -eq 2 }
  try {
    # (a) RAM [u] -> khoa doi sang tep da co hoi thoai 1..2 -> HistAdd(a): u va a cung o hoi thoai 3 (HistWriter dich histConv; r.C phai lay lai sau HistWriter)
    $pa = @{ n = 'Drawing1.dwg' }; $ui = NewUi $pa
    HAdd 'u' 'ram-u-a'
    $tga = NewDoc; PreFile $tga
    $pa.n = $tga; M 'HistRekey' @($tga); HAdd 'a' 'ram-a-a'
    $ra = @(HRecs $tga)
    Check 'H13a UI: tep da co hoi thoai 1..2 con nguyen' (OldIntact $tga) ((HRecs $tga | ConvertTo-Json -Compress))
    Check 'H13a UI: u (tu RAM) o hoi thoai 3' (@($ra | Where-Object { $_.t -eq 'u' -and $_.text -eq 'ram-u-a' -and $_.c -eq 3 }).Count -eq 1) ((HRecs $tga | ConvertTo-Json -Compress))
    Check 'H13a UI: a ghi sau HistWriter cung o hoi thoai 3 (khong roi vao hoi thoai cu)' (@($ra | Where-Object { $_.t -eq 'a' -and $_.text -eq 'ram-a-a' -and $_.c -eq 3 }).Count -eq 1) ((HRecs $tga | ConvertTo-Json -Compress))
    Check 'H13a UI: histConv = 3' ((F 'histConv') -eq 3) (F 'histConv')
    M 'Shutdown' @()

    # (b) Shutdown khi ban ve van la DrawingN (QuitWillStart chay TRUOC hop "Luu thay doi?") roi SaveComplete .dwg: RAM duoc ghi ra tep
    $pb = @{ n = 'Drawing2.dwg' }; $ui = NewUi $pb
    HAdd 'u' 'ram-u-b'; HAdd 'a' 'ram-a-b'
    M 'Shutdown' @()
    $tgb = NewDoc
    Check 'H13b UI: Shutdown khi chua luu: chua co tep' ((FLen $tgb) -eq -1)
    M 'OnSaved' @([string]($tgb + '.sv$'))   # autosave: bo qua, van cho
    M 'OnSaved' @([string]$tgb)
    $rb = @(HRecs $tgb)
    Check 'H13b UI: SaveComplete sau Shutdown: tep co c, u, a' ((@($rb | ForEach-Object { $_.t }) -join '') -eq 'cua') ((HRecs $tgb | ConvertTo-Json -Compress))
    Check 'H13b UI: chu dung' (@($rb | Where-Object { $_.text -eq 'ram-u-b' }).Count -eq 1 -and @($rb | Where-Object { $_.text -eq 'ram-a-b' }).Count -eq 1)
    $lb = FLen $tgb
    M 'OnSaved' @([string]$tgb)
    Check 'H13b UI: SaveComplete lan hai khong ghi them (RAM da xoa)' ((FLen $tgb) -eq $lb) ((FLen $tgb))

    # (b2) Shutdown khi da co ten that: ghi dan ngay trong Shutdown (QuitWillStart / DocumentToBeDestroyed sau khi luu)
    $pb2 = @{ n = 'Drawing3.dwg' }; $ui = NewUi $pb2
    HAdd 'u' 'ram-u-b2'
    $tgb2 = NewDoc; $pb2.n = $tgb2
    M 'Shutdown' @()
    Check 'H13b2 UI: Shutdown sau khi luu: tep co c, u' ((@(HRecs $tgb2 | ForEach-Object { $_.t }) -join '') -eq 'cu') ((HRecs $tgb2 | ConvertTo-Json -Compress))

    # (c) khong chat trong Drawing1, "luu thanh" X.dwg da co hoi thoai 1..2, roi chat: hoi thoai 3 (khong tron vao hoi thoai 1)
    $pc = @{ n = 'Drawing4.dwg' }; $ui = NewUi $pc
    $tgc = NewDoc; PreFile $tgc
    $pc.n = $tgc; M 'HistRekey' @($tgc)
    HAdd 'u' 'sau-luu'; HAdd 'a' 'dap-luu'
    $rc = @(HRecs $tgc)
    Check 'H13c UI: hoi thoai 1..2 nguyen, chat moi o hoi thoai 3 (c + u + a)' ((OldIntact $tgc) -and @($rc | Where-Object { $_.c -eq 3 }).Count -eq 3 -and @($rc | Where-Object { $_.c -eq 1 -and $_.text -eq 'sau-luu' }).Count -eq 0) ((HRecs $tgc | ConvertTo-Json -Compress))
    M 'Shutdown' @()
  } catch { Check 'H13 UI: ngoai le' $false $_.Exception.Message }

  # ---- 3.3.3 (review): nhanh song cua SaveComplete hoan + so lai docName; xoa lich su phu RAM; epoch "Xoa toan bo"; giu RAM khi khong mo duoc tep
  function Case($name, [scriptblock]$b) { try { & $b } catch { Check "$name ngoai le" $false $_.Exception.Message } }
  function RamN { @((F 'histRam')).Count }
  function Types($name) { (@(HRecs $name | ForEach-Object { $_.t }) -join '') }
  Case 'H13d' {   # luu thanh X.dwg khi ban ve song: OnSaved hoan (BeginInvoke Background), OnSavedNow so docName voi X
    $pd = @{ n = 'Drawing5.dwg' }; $ui = NewUi $pd
    HAdd 'u' 'ram-u-d'
    $tgd = NewDoc; $pd.n = $tgd
    M 'OnSaved' @([string]$tgd)
    Check 'H13d UI: OnSaved hoan, chua ghi ngay trong SaveComplete' ((FLen $tgd) -eq -1) ((FLen $tgd))
    WaitFor { (FLen $tgd) -ne -1 } 10
    Check 'H13d UI: sau khi hoan, tep co c, u' ((Types $tgd) -eq 'cu') ((HRecs $tgd | ConvertTo-Json -Compress))
    M 'Shutdown' @()
  }
  Case 'H13e' {   # luu BAN SAO: docName van la DrawingN (hoac ten khac) -> khong khoa, khong tep
    $pe = @{ n = 'Drawing6.dwg' }; $ui = NewUi $pe
    HAdd 'u' 'ram-u-e'
    $tge = NewDoc
    M 'OnSaved' @([string]$tge); WaitFor { $false } 1
    M 'OnSavedNow' @([string]$tge)
    Check 'H13e UI: docName con Drawing6.dwg, fn = x.dwg: khong tep, RAM con, khoa null' ((FLen $tge) -eq -1 -and (RamN) -eq 1 -and $null -eq (F 'histKey')) ("len=" + (FLen $tge) + " ram=" + (RamN))
    $other = NewDoc; $pe.n = $other   # docName la tep THAT khac fn
    M 'OnSavedNow' @([string]$tge)
    Check 'H13e UI: docName = tep khac fn (khoa khac): khong tep, khong khoa' ((FLen $tge) -eq -1 -and (FLen $other) -eq -1 -and $null -eq (F 'histKey') -and (RamN) -eq 1)
    M 'Shutdown' @()
    Check 'H13e UI: Shutdown theo ten that ghi RAM (Send / Shutdown van ghi theo ten that)' ((Types $other) -eq 'cu') ((HRecs $other | ConvertTo-Json -Compress))
  }
  Case 'H13f' {   # Shutdown khi chua luu -> "Xoa toan bo lich su" (epoch) -> SaveComplete: khong ghi
    $pf = @{ n = 'Drawing7.dwg' }; $ui = NewUi $pf
    HAdd 'u' 'ram-u-f'
    M 'Shutdown' @()
    $uf = $ui
    $ui = NewUi @{ n = 'Drawing8.dwg' }; ConfirmSet 1; M 'DeleteAllHistory' @(); ConfirmSet 0; M 'Shutdown' @()
    $tgf = NewDoc
    $ui = $uf; M 'OnSaved' @([string]$tgf)
    Check 'H13f UI: sau Xoa toan bo, SaveComplete khong ghi tep' ((FLen $tgf) -eq -1) ((FLen $tgf))
    Check 'H13f UI: RAM bi bo' ((RamN) -eq 0) ((RamN))
  }
  Case 'H13g' {   # histShut ma khong mo duoc tep (dang bi giu): giu RAM + dang ky, lan luu sau ghi duoc
    $tgg = NewDoc; $kg = HKey $tgg
    $gh = [Activator]::CreateInstance($histT, [object[]]@([string]$histDir, [string]$kg)); $histT.GetMethod('Open').Invoke($gh, @()) | Out-Null
    $pg = @{ n = 'Drawing9.dwg' }; $ui = NewUi $pg
    HAdd 'u' 'ram-u-g'
    M 'Shutdown' @()
    M 'OnSaved' @([string]$tgg)
    Check 'H13g UI: tep dang bi giu: RAM con nguyen, van cho SaveComplete' ((RamN) -eq 1 -and (F 'histShut') -eq $true) ("ram=" + (RamN))
    $histT.GetMethod('Dispose').Invoke($gh, @()) | Out-Null
    M 'OnSaved' @([string]$tgg)
    Check 'H13g UI: giai phong tep roi luu lai: ghi c, u va xoa RAM' ((Types $tgg) -eq 'cu' -and (RamN) -eq 0) ((HRecs $tgg | ConvertTo-Json -Compress))
  }
  Case 'H13h' {   # "Xoa lich su ban ve nay" khi ban ve chua luu: xoa ca RAM (co xac nhan)
    $ph = @{ n = 'Drawing10.dwg' }; $ui = NewUi $ph
    HAdd 'u' 'ram-u-h'
    ConfirmSet 0; M 'DeleteDrawingHistory' @(); ConfirmSet 0
    Check 'H13h UI: huy xac nhan -> RAM con' ((RamN) -eq 1) ((RamN))
    ConfirmSet 1; M 'DeleteDrawingHistory' @(); ConfirmSet 0
    Check 'H13h UI: xac nhan -> RAM rong + ghi chu "Da xoa hoi thoai chua luu"' ((RamN) -eq 0 -and (AllChat) -like '*Đã xoá hội thoại chưa lưu*') ((RamN))
    $tgh = NewDoc; $ph.n = $tgh
    M 'OnSavedNow' @([string]$tgh)
    Check 'H13h UI: luu sau do khong ghi gi (RAM da xoa)' ((FLen $tgh) -eq -1) ((FLen $tgh))
    M 'Shutdown' @()
  }
  Case 'H13i' {   # M-2: tran RAM 500 khong bo dau bo phien (s:null)
    $pi = @{ n = 'Drawing11.dwg' }; $ui = NewUi $pi
    1..500 | ForEach-Object { HAdd 'u' "n$_" }
    HAdd 'u' 'qua-tran'
    $sr = [Activator]::CreateInstance($hrT); $hrT.GetField('T').SetValue($sr, 's'); $hrT.GetField('P').SetValue($sr, 'claude'); M 'HistAdd' @($sr) | Out-Null
    Check 'H13i UI: RAM tran 500: u thu 501 bi bo, s:null van vao (501 muc)' ((RamN) -eq 501) ((RamN))
    M 'Shutdown' @()
  }
  Case 'H13l' {   # m-2: xoa hoi thoai chua luu cung don transcript Claude cua sid trong RAM (BrainClean), giu transcript khac
    $pl = @{ n = 'Drawing14.dwg' }; $ui = NewUi $pl
    $sidL = [guid]::NewGuid().ToString(); $sidO = [guid]::NewGuid().ToString()
    $pdir = Join-Path $home1 '.claude\projects\p1'; New-Item -ItemType Directory -Force $pdir | Out-Null
    [IO.File]::WriteAllText((Join-Path $pdir "$sidL.jsonl"), 'x'); [IO.File]::WriteAllText((Join-Path $pdir "$sidO.jsonl"), 'x')
    HAdd 'u' 'ram-u-l'
    $sr = [Activator]::CreateInstance($hrT); $hrT.GetField('T').SetValue($sr, 's'); $hrT.GetField('P').SetValue($sr, 'claude'); $hrT.GetField('Sid').SetValue($sr, $sidL); M 'HistAdd' @($sr) | Out-Null
    ConfirmSet 1; M 'DeleteDrawingHistory' @(); ConfirmSet 0
    Check 'H13l UI: RAM rong, transcript Claude cua sid trong RAM bi xoa, transcript khac con, ghi chu co "kem 1 muc"' ((RamN) -eq 0 -and -not (Test-Path (Join-Path $pdir "$sidL.jsonl")) -and (Test-Path (Join-Path $pdir "$sidO.jsonl")) -and (AllChat) -like '*Đã xoá hội thoại chưa lưu (kèm 1 mục*') ("ram=" + (RamN) + " | " + (AllChat))
    M 'Shutdown' @()
  }
  Case 'H13j' {   # sau Shutdown (DocumentToBeDestroyed), OnSavedNow hoan KHONG duoc cham docName() (Document da / sap bi huy -> d.Name co the AccessViolation)
    $pj = [pscustomobject]@{ n_ = 'Drawing12.dwg'; cnt = 0 }
    Add-Member -InputObject $pj -MemberType ScriptProperty -Name n -Value { $this.cnt++; $this.n_ }
    $ui = NewUi $pj
    HAdd 'u' 'ram-u-j'
    M 'Shutdown' @()
    $c0 = $pj.cnt
    $tgj = NewDoc
    M 'OnSavedNow' @([string]$tgj)
    Check 'H13j UI: OnSavedNow sau Shutdown khong goi docName() (so lan goi khong tang)' ($pj.cnt -eq $c0 -and $c0 -ge 1) ("truoc=$c0 sau=$($pj.cnt)")
    Check 'H13j UI: va khong ghi tep' ((FLen $tgj) -eq -1)
  }
  }
  }
} finally {
  try { M 'Shutdown' @() } catch { }
  Get-Process -Name 'fake-codex', 'fake-agy', 'fake-claude' -ErrorAction SilentlyContinue | Where-Object { $_.Path -in @($fc, $fg, $fk) } | Stop-Process -Force -ErrorAction SilentlyContinue
  try { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($rk, $false) } catch { }
  Start-Sleep -Milliseconds 300
  Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}
"$($n - $bad)/$n PASS"
if ($bad -ne 0) { exit 1 }
