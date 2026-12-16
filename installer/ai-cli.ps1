# Cai/kiem Codex CLI va Antigravity CLI (agy, thay Gemini CLI tu 3.3.0) cho Setup "Claude AI cho AutoCAD" (spec-multi-provider par.6, review L4). Khong in du lieu tai khoan. Chi ASCII (PowerShell 5.1 doc tep khong BOM theo ANSI).
#   -Mode install-codex  -Dest <...\cli>    tai codex (tar.gz), kiem byte + SHA-256 TRUOC khi giai nen, tar -tvf, SHA-256 exe + chu ky OpenAI, chep ra <Dest>\codex\codex.exe, kiem LAI tep da chep, roi moi --version
#                                        them codex-code-mode-host.exe (asset .exe ghim byte + SHA-256 + chu ky OpenAI, kiem truoc va sau khi chep, KHONG BAO GIO chay) canh codex.exe; xoa codex-resources + codex-package.json neu co
#   -Mode install-agy -Dest <...\cli>       agy.exe (1 tep, ghim byte + SHA-512 + SHA-256 + chu ky Google LLC) -> <Dest>\agy\agy.exe; go <Dest>\node, <Dest>\gemini cu. KHONG BAO GIO chay install / update / install.ps1
#   -Mode status-codex   -Path <codex.exe>  ma 0 = da dang nhap, 1 = chua, 2 = het gio/loi/exe khong dung. KHONG in gi (stdout/stderr cua codex bi bo)
#   -Mode login-codex    -Dest <...\cli>    mo "codex login" (ChatGPT, trinh duyet) trong console nay, CODEX_HOME = <app>\codex-home (khoa ACL), toi da 10 phut
#   -Source <thu_muc>                       CHI DE TEST: lay tep da tai san (ten tep co dinh) thay vi tai tu mang. Hash/byte/chu ky van kiem DUNG nhu khi tai.
#   -ProgramData <thu_muc>                  CHI DE TEST (chi co tac dung khi co -Source): thay %ProgramData% khi kiem cau hinh Codex cap may.
# status-codex / login-codex KHONG chay codex.exe neu %ProgramData%\OpenAI\Codex co tep (H1, giong palette): status ma 2, login ma 4.
# Bo cuc: <app>\cli\codex\codex.exe, <app>\cli\agy\agy.exe; CODEX_HOME = <app>\codex-home (Dest co ten cuoi "cli").
# Ma thoat: 0 ok; 3 kiem hash/byte/tar/chu ky that bai (chua chep gi vao Dest hoac da go); 4 chep/chay thu that bai; 5 loi khac (mang...); status: 0/1/2 nhu tren.
param(
    [Parameter(Mandatory = $true)][ValidateSet('install-codex', 'install-agy', 'status-codex', 'login-codex')][string]$Mode,
    [string]$Dest,
    [string]$Path,
    [string]$Source,
    [string]$ProgramData
)
$env:PSModulePath = "$PSHOME\Modules"   # Setup chay tu pwsh 7 thua PSModulePath cua PS7 -> powershell.exe 5.1 nap nham module 7.x (mat Get-FileHash / Get-AuthenticodeSignature); chi dung module cua 5.1
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# ---- hang ghim (gia tri T0, spec par.6). Doi ban = do lai + doi o day ----
$CodexTag = 'rust-v0.171.0'; $CodexAsset = 'codex-x86_64-pc-windows-msvc.exe.tar.gz'; $CodexBytes = 135280364
$CodexSha = '4cfd8acd6dd74ccba36393c33b460907e907a8c19051e16a0d0a9783ae0246c5'; $CodexEntry = 'codex-x86_64-pc-windows-msvc.exe'
$CodexExeSha = 'cefea4ffee1fff04983a99c0dda99944d8b380e891e740a28b32f4b815a6e0b7'; $CodexSigner = 'OpenAI OpCo, LLC'; $CodexVer = '0.171.0'
# Host code mode (model ChatGPT chay JS qua tool exec trong codex-code-mode-host.exe; thieu host -> "code-mode host is disabled"): asset .exe THUONG (khong zip) cua cung release, cung signer. docs\review-codex-code-mode.md G1
$CodeModeHostAsset = 'codex-code-mode-host-x86_64-pc-windows-msvc.exe'; $CodeModeHostBytes = 80723760
$CodeModeHostSha = 'aa02c6460ec6e2cd67d0d402d4fb5a4dc55d1a9b726596fae3534d4dfb023a16'
# Antigravity CLI (spec-antigravity par.3): ghim cung, KHONG doc manifest luc cai. Nang ban = doi 6 hang so + chay lai p2b/p2c
$AgyVer = '1.5.13'; $AgyLeaf = 'cli_windows_x64.exe'
$AgyUrl = 'https://storage.googleapis.com/antigravity-public/antigravity-cli/1.5.13-5999302598852608/windows-x64/cli_windows_x64.exe'
$AgyBytes = 236040344
$AgySha512 = '6b80a17a2bc34a969ed9ba31500a8201b0b4aad3e7fe061374022d161fec8bd7de49b6dc069a6ac67a90632e8671bbe860a7e94309bc5adbc536d27a75a86b58'
$AgySha256 = '91bd7720100dec46acd5a852e8291e5704eb753f5801c625950a15dc414fdf0a'; $AgySigner = 'Google LLC'
$CodexUrl = 'https://github.com/openai/codex/releases/download/' + $CodexTag + '/' + $CodexAsset
$CodeModeHostUrl = 'https://github.com/openai/codex/releases/download/' + $CodexTag + '/' + $CodeModeHostAsset


# Bien chon cach xac thuc: PHAI trung tap literal AuthPrefixes/AuthNames trong Attachments.cs (IsAuthVar) va claude-cli.ps1; tests\test_spawn_sites.py so cac ben.
# Chi dung de xoa khoi env cua tien trinh con (status/login/--version), khong dung env cua chinh script nay.
$AuthPrefixes = @('ANTHROPIC_', 'CLAUDE_CODE_USE_', 'CLAUDE_CODE_OAUTH_', 'OPENAI_', 'CODEX_', 'AZURE_OPENAI_', 'DEEPSEEK_', 'OPENROUTER_', 'GEMINI_', 'GOOGLE_GENAI_', 'GOOGLE_CLOUD_', 'GOOGLE_GEMINI_', 'GOOGLE_VERTEX_', 'VERTEX_')
$AuthNames = @('AWS_BEARER_TOKEN_BEDROCK', 'CLAUDE_API_KEY', 'GOOGLE_API_KEY', 'GOOGLE_APPLICATION_CREDENTIALS')
function Test-AuthVar([string]$Name) {
    foreach ($x in $AuthPrefixes) { if ($Name.StartsWith($x, [StringComparison]::OrdinalIgnoreCase)) { return $true } }
    foreach ($x in $AuthNames) { if ([string]::Equals($Name, $x, [StringComparison]::OrdinalIgnoreCase)) { return $true } }
    return $false
}

# Bien moi truong lam doi hanh vi/ghi log cua CLI (Prov.IsScrubVar, M2): PHAI trung tap literal ScrubPrefixes/ScrubKeep/ScrubNames trong Providers.cs (tests\test_spawn_sites.py so)
$ScrubPrefixes = @('NODE_', 'npm_config_', 'AGY_', 'ANTIGRAVITY_', 'JETSKI_', 'CLOUD_CODE_')
$ScrubKeep = @('NODE_EXTRA_CA_CERTS')
$ScrubNames = @('DEBUG', 'DEBUG_MODE', 'RUST_LOG', 'RUST_BACKTRACE', 'CLOUD_SHELL')
function Test-ScrubVar([string]$Name) {
    foreach ($x in $ScrubKeep) { if ([string]::Equals($Name, $x, [StringComparison]::OrdinalIgnoreCase)) { return $false } }
    foreach ($x in $ScrubPrefixes) { if ($Name.StartsWith($x, [StringComparison]::OrdinalIgnoreCase)) { return $true } }
    foreach ($x in $ScrubNames) { if ([string]::Equals($Name, $x, [StringComparison]::OrdinalIgnoreCase)) { return $true } }
    return $false
}

function Stop-With([int]$Rc, [string]$Msg) { throw ('E' + $Rc + ':' + $Msg) }

# H1 (giong Prov.CodexMachineConfigProblem): Codex doc %ProgramData%\OpenAI\Codex\{requirements,config}.toml, tai khoan khac co the dat tep o do. $true = CO VAN DE (co tep o bat ky cap,
# la lien ket, khong doc duoc, hoac khong xac dinh duoc %ProgramData%) -> KHONG chay codex.exe.
function Test-CodexMachineConfig {
    try {
        $pd = [Environment]::GetFolderPath('CommonApplicationData')
        if ($Source -and $ProgramData) { $pd = $ProgramData }   # chi de test
        if ([string]::IsNullOrEmpty($pd)) { return $true }
        $d = Join-Path $pd 'OpenAI\Codex'
        if (-not (Test-Path -LiteralPath $d)) { return $false }
        if ((Get-Item -LiteralPath $d -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return $true }
        $f = Get-ChildItem -LiteralPath $d -Recurse -Force -File -ErrorAction Stop | Select-Object -First 1
        return ($null -ne $f)
    } catch { return $true }
}

# R1 (giong Prov.AgyMachineConfigProblem): agy doc %ProgramData%\Antigravity\admin_settings.json (gateway, proxy, chung chi, chinh sach quyen) va co chuoi cung C:\ProgramData. $true = CO VAN DE
# (co tep o bat ky cap, la lien ket, khong doc duoc, hoac khong xac dinh duoc %ProgramData%) -> KHONG chay agy.exe.
function Test-AgyMachineConfig {
    try {
        $pd = [Environment]::GetFolderPath('CommonApplicationData')
        if ($Source -and $ProgramData) { $pd = $ProgramData }   # chi de test
        if ([string]::IsNullOrEmpty($pd)) { return $true }
        foreach ($d in @((Join-Path $pd 'Antigravity'), 'C:\ProgramData\Antigravity')) {
            if (-not (Test-Path -LiteralPath $d)) { continue }
            if ((Get-Item -LiteralPath $d -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return $true }
            $f = Get-ChildItem -LiteralPath $d -Recurse -Force -File -ErrorAction Stop | Select-Object -First 1
            if ($null -ne $f) { return $true }
        }
        return $false
    } catch { return $true }
}

# R3: env cua agy dung theo DANH SACH TRANG (PHAI trung $AgyKeep / AgyKeepPrefix trong Providers.cs; tests\test_spawn_sites.py so)
$AgyKeep = @('SystemRoot', 'windir', 'ComSpec', 'PATHEXT', 'SystemDrive', 'ProgramData', 'ProgramFiles', 'ProgramFiles(x86)', 'ProgramW6432', 'CommonProgramFiles', 'CommonProgramFiles(x86)', 'CommonProgramW6432', 'TEMP', 'TMP', 'USERNAME', 'USERDOMAIN', 'COMPUTERNAME', 'NUMBER_OF_PROCESSORS', 'OS', 'USERPROFILE', 'HOME', 'APPDATA', 'LOCALAPPDATA', 'HTTP_PROXY', 'HTTPS_PROXY', 'NO_PROXY', 'SSL_CERT_FILE', 'NODE_EXTRA_CA_CERTS', 'CAD_CLAUDE_PIN_FILE', 'CAD_CLAUDE_ACAD_PID', 'CAD_CLAUDE_SKILL_DRAFTS', 'CAD_CLAUDE_ATT_DIR', 'CAD_CLAUDE_SKILLS')
$AgyKeepPrefix = @('PROCESSOR_')
function Test-AgyKeepVar([string]$Name) {
    if (Test-ScrubVar $Name) { return $false }
    foreach ($x in $AgyKeep) { if ([string]::Equals($Name, $x, [StringComparison]::OrdinalIgnoreCase)) { return $true } }
    foreach ($x in $AgyKeepPrefix) { if ($Name.StartsWith($x, [StringComparison]::OrdinalIgnoreCase)) { return $true } }
    return $false
}

function Get-Sha512Hex([string]$File) { return (Get-FileHash -LiteralPath $File -Algorithm SHA512).Hash.ToLowerInvariant() }

function Test-Signed([string]$File, [string]$Signer) {
    $s = Get-AuthenticodeSignature -LiteralPath $File
    if ($s.Status -ne 'Valid' -or $null -eq $s.SignerCertificate) { return $false }
    return ($s.SignerCertificate.GetNameInfo('SimpleName', $false) -eq $Signer)
}

function Get-Sha256([string]$File) { return (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant() }

function Get-Sha512B64([string]$File) {
    $fs = [IO.File]::OpenRead($File)
    try { $h = [Security.Cryptography.SHA512]::Create(); try { return [Convert]::ToBase64String($h.ComputeHash($fs)) } finally { $h.Dispose() } }
    finally { $fs.Dispose() }
}

function Test-ReparseTree([string]$Root) {
    $it = Get-Item -LiteralPath $Root -Force
    if (($it.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $true }
    foreach ($f in Get-ChildItem -LiteralPath $Root -Recurse -Force) { if (($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $true } }
    return $false
}

# Lay tep: -Source (test) hoac tai tu URL co dinh; kiem DUNG so byte. Khong chay/giai nen gi o day.
function Get-Pinned([string]$Url, [string]$Leaf, [string]$Out, [long]$Bytes) {
    if ($Source) {
        if (-not [IO.Path]::IsPathRooted($Source)) { Stop-With 5 'Source phai la duong dan tuyet doi' }
        $src = Join-Path $Source $Leaf
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { Stop-With 5 ('khong co ' + $Leaf + ' trong Source') }
        Copy-Item -LiteralPath $src -Destination $Out
    } else {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
        [Net.WebRequest]::DefaultWebProxy.Credentials = [Net.CredentialCache]::DefaultNetworkCredentials
        Invoke-WebRequest -Uri $Url -OutFile $Out -TimeoutSec 1800 -UseBasicParsing
    }
    if ((Get-Item -LiteralPath $Out).Length -ne $Bytes) { Stop-With 3 ($Leaf + ': sai so byte') }
}

function Get-Tar {
    $t = Join-Path $env:SystemRoot 'System32\tar.exe'
    if (-not (Test-Path -LiteralPath $t -PathType Leaf)) { Stop-With 5 'khong co tar.exe cua Windows' }
    return $t
}

# tar -tvf: moi dong phai la mot muc kieu '-' (tep) hoac 'd' (thu muc); ten bat dau bang $Prefix, khong co '\', ':', ky tu dieu khien, doan '..'/'.', doan ket thuc '.' hoac ' '
function Get-TarEntries([string]$Archive, [string]$Prefix) {
    $tar = Get-Tar
    $ErrorActionPreference = 'Continue'   # stderr cua tar.exe khong duoc thanh loi dung chuong trinh; ma thoat quyet dinh
    $lines = & $tar -tvf $Archive 2>&1
    $ec = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($ec -ne 0) { Stop-With 3 'tar -tvf loi' }
    $res = New-Object System.Collections.ArrayList
    foreach ($l in $lines) {
        $s = [string]$l
        if ($s -notmatch '^([-dlhcbps])[-rwxsStT]{9}\s+\d+\s+\S+\s+\S+\s+\d+\s+\S+\s+\d+\s+\S+\s+(.+)$') { Stop-With 3 'dong liet ke tar la' }
        $type = $Matches[1]; $name = $Matches[2]
        if ($type -ne '-' -and $type -ne 'd') { Stop-With 3 'tar co muc khong phai tep/thu muc (lien ket, thiet bi...)' }
        if (-not $name.StartsWith($Prefix, [StringComparison]::Ordinal)) { Stop-With 3 'tar co ten ngoai thu muc dung' }
        if ($name -match '[\\:\x00-\x1f\x7f]') { Stop-With 3 'tar co ten chua \ : hoac ky tu dieu khien' }
        foreach ($seg in $name.Split('/')) {
            if ($seg -eq '..' -or $seg -eq '.') { Stop-With 3 'tar co doan .. hoac .' }
            if ($seg -ne '' -and $seg -match '[. ]$') { Stop-With 3 'tar co doan ket thuc bang dau cham/khoang trang' }
        }
        [void]$res.Add([pscustomobject]@{ Type = $type; Name = $name })
    }
    if ($res.Count -eq 0) { Stop-With 3 'tar rong' }
    return $res
}

function Invoke-Tar([string[]]$TarArgs) {
    $tar = Get-Tar
    $ErrorActionPreference = 'Continue'
    & $tar @TarArgs 2>&1 | Out-Null
    $ec = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($ec -ne 0) { Stop-With 3 'tar giai nen loi' }
}

# Chay mot chuong trinh, doi toi da $Sec giay (het gio -> kill), tra @{ Rc; Out }. Env con: bo moi bien xac thuc, them $Env (hashtable). Khong in ra.
function Invoke-Capture([string]$Exe, [string]$ArgLine, [int]$Sec, [hashtable]$Env) {
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo.FileName = $Exe
    $p.StartInfo.Arguments = $ArgLine
    $p.StartInfo.UseShellExecute = $false
    $p.StartInfo.CreateNoWindow = $true
    $p.StartInfo.RedirectStandardOutput = $true
    $p.StartInfo.RedirectStandardError = $true
    $drop = @(); foreach ($k in $p.StartInfo.EnvironmentVariables.Keys) { if ((Test-AuthVar ([string]$k)) -or (Test-ScrubVar ([string]$k))) { $drop += [string]$k } }
    foreach ($k in $drop) { $p.StartInfo.EnvironmentVariables.Remove($k) }
    if ($Env) { foreach ($k in $Env.Keys) { $p.StartInfo.EnvironmentVariables[[string]$k] = [string]$Env[$k] } }
    [void]$p.Start()
    $o = $p.StandardOutput.ReadToEndAsync()
    $null = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($Sec * 1000)) { try { $p.Kill() } catch { }; return @{ Rc = -1; Out = '' } }
    $p.WaitForExit()
    return @{ Rc = $p.ExitCode; Out = $o.Result }
}

# --version cua agy: env danh sach trang, 4 bien profile + TEMP/TMP = thu muc tam (khong dung profile that), PATH co dinh. Khong in ra.
function Invoke-CaptureAgy([string]$Exe, [string]$ArgLine, [int]$Sec, [string]$Tmp) {
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo.FileName = $Exe
    $p.StartInfo.Arguments = $ArgLine
    $p.StartInfo.UseShellExecute = $false
    $p.StartInfo.CreateNoWindow = $true
    $p.StartInfo.RedirectStandardOutput = $true
    $p.StartInfo.RedirectStandardError = $true
    $env0 = $p.StartInfo.EnvironmentVariables
    $keep = @{}; foreach ($k in $env0.Keys) { if (Test-AgyKeepVar ([string]$k)) { $keep[[string]$k] = [string]$env0[$k] } }
    $env0.Clear()
    foreach ($k in $keep.Keys) { $env0[$k] = $keep[$k] }
    $prof = Join-Path $Tmp 'agyhome'
    foreach ($d in @('AppData\Roaming', 'AppData\Local\Temp')) { New-Item -ItemType Directory -Force -Path (Join-Path $prof $d) | Out-Null }
    $env0['USERPROFILE'] = $prof; $env0['HOME'] = $prof
    $env0['APPDATA'] = Join-Path $prof 'AppData\Roaming'; $env0['LOCALAPPDATA'] = Join-Path $prof 'AppData\Local'
    $env0['TEMP'] = Join-Path $prof 'AppData\Local\Temp'; $env0['TMP'] = $env0['TEMP']
    $sr = $env:SystemRoot
    $env0['PATH'] = $sr + '\System32;' + $sr + ';' + $sr + '\System32\WindowsPowerShell\v1.0'
    [void]$p.Start()
    $o = $p.StandardOutput.ReadToEndAsync()
    $null = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($Sec * 1000)) { try { $p.Kill() } catch { }; return @{ Rc = -1; Out = '' } }
    $p.WaitForExit()
    return @{ Rc = $p.ExitCode; Out = $o.Result }
}

function New-Tmp {
    $d = Join-Path ([IO.Path]::GetTempPath()) ('cad-mcp-ai-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $d | Out-Null
    return $d
}

function Test-CliDest([string]$D) {
    if ([string]::IsNullOrEmpty($D) -or -not [IO.Path]::IsPathRooted($D)) { Stop-With 5 'Dest khong hop le' }
    $D = [IO.Path]::GetFullPath($D).TrimEnd('\')
    if ([IO.Path]::GetFileName($D) -ne 'cli') { Stop-With 5 'Dest phai co ten cuoi "cli"' }
    if ((Test-Path -LiteralPath $D) -and ((Get-Item -LiteralPath $D -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { Stop-With 5 'Dest la lien ket' }
    return $D
}

function Remove-Quiet([string]$P) { if (Test-Path -LiteralPath $P) { Remove-Item -LiteralPath $P -Recurse -Force -ErrorAction SilentlyContinue } }

# thu muc rieng khoa ACL: chi user hien tai + SYSTEM (khop Prov.LockDir trong Providers.cs)
function Lock-Dir([string]$D) {
    $sec = New-Object Security.AccessControl.DirectorySecurity
    $sec.SetAccessRuleProtection($true, $false)
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $sys = New-Object Security.Principal.SecurityIdentifier ([Security.Principal.WellKnownSidType]::LocalSystemSid, $null)
    foreach ($sid in @($me, $sys)) {
        $sec.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
    }
    $di = New-Object IO.DirectoryInfo $D
    if (-not $di.Exists) { $di.Create($sec) }   # C3: Create im lang thanh cong va KHONG ap ACL neu tien trinh khac vua tao thu muc (dua) -> doc lai roi moi ap ACL
    $di = New-Object IO.DirectoryInfo $D
    if (($di.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Stop-With 5 'thu muc rieng la lien ket' }
    # chu phai la user hien tai (hoac Administrators khi token la quan tri: Windows dat chu mac dinh la nhom do) - giong Prov.OwnerOk
    $owner = $di.GetAccessControl().GetOwner([Security.Principal.SecurityIdentifier])
    $admins = New-Object Security.Principal.SecurityIdentifier ([Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)
    $isAdmin = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not ($owner -and ($owner.Equals($me) -or ($isAdmin -and $owner.Equals($admins))))) { Stop-With 5 'thu muc rieng thuoc tai khoan khac' }
    $di.SetAccessControl($sec)
}

function Test-CodexExe([string]$Exe) { return ((Get-Sha256 $Exe) -eq $CodexExeSha) -and (Test-Signed $Exe $CodexSigner) }

# Host code mode: dung byte (Get-Pinned) da kiem o noi goi; o day SHA-256 + chu ky OpenAI. KHONG BAO GIO chay host (khong co --version) - chi hash/chu ky
function Assert-CodeModeHost([string]$File) {
    if ((Get-Sha256 $File) -ne $CodeModeHostSha) { Stop-With 3 'codex-code-mode-host.exe: SHA-256 sai - KHONG chep/dung' }
    if (-not (Test-Signed $File $CodexSigner)) { Stop-With 3 'codex-code-mode-host.exe: chu ky khong phai OpenAI OpCo, LLC - KHONG chep/dung' }
}

# Codex uu tien host trong codex-resources (khi co codex-package.json) truoc host canh codex.exe: Setup so huu thu muc nay -> go neu co. Lien ket thi chi go lien ket, khong theo vao
function Remove-Planted([string]$P) {
    if (-not (Test-Path -LiteralPath $P)) { return }
    $it = Get-Item -LiteralPath $P -Force
    if ($it.Attributes -band [IO.FileAttributes]::ReparsePoint) { $it.Delete() } else { Remove-Item -LiteralPath $P -Recurse -Force }
    if (Test-Path -LiteralPath $P) { Stop-With 3 ('khong go duoc ' + (Split-Path -Leaf $P)) }
}

function Install-Codex([string]$Cli) {
    $tmp = New-Tmp
    $made = $null
    try {
        $tgz = Join-Path $tmp $CodexAsset
        Get-Pinned $CodexUrl $CodexAsset $tgz $CodexBytes
        if ((Get-Sha256 $tgz) -ne $CodexSha) { Stop-With 3 'SHA-256 codex tar.gz sai - KHONG giai nen' }
        $ents = @(Get-TarEntries $tgz $CodexEntry)
        if ($ents.Count -ne 1 -or $ents[0].Name -ne $CodexEntry -or $ents[0].Type -ne '-') { Stop-With 3 'tar codex phai co dung 1 tep codex-...exe' }
        $x = Join-Path $tmp 'x'
        New-Item -ItemType Directory -Path $x | Out-Null
        Invoke-Tar @('-xzf', $tgz, '-C', $x)
        if (Test-ReparseTree $x) { Stop-With 3 'giai nen co lien ket' }
        $exe = Join-Path $x $CodexEntry
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { Stop-With 3 'khong thay codex.exe sau giai nen' }
        if (-not (Test-CodexExe $exe)) { Stop-With 3 'codex.exe: SHA-256 hoac chu ky khong phai OpenAI OpCo, LLC - KHONG chay' }
        # host code mode: tai + kiem byte/SHA-256/chu ky tren tep tam TRUOC khi chep gi vao Dest
        $hostTmp = Join-Path $tmp $CodeModeHostAsset
        Get-Pinned $CodeModeHostUrl $CodeModeHostAsset $hostTmp $CodeModeHostBytes
        Assert-CodeModeHost $hostTmp
        $dir = Join-Path $Cli 'codex'
        $final = Join-Path $dir 'codex.exe'
        $hostFinal = Join-Path $dir 'codex-code-mode-host.exe'
        if (Test-Path -LiteralPath $dir) { if ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { Stop-With 5 'thu muc codex la lien ket' } }
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $made = $dir
        Remove-Planted (Join-Path $dir 'codex-resources')
        Remove-Planted (Join-Path $dir 'codex-package.json')
        Copy-Item -LiteralPath $exe -Destination $final -Force
        Copy-Item -LiteralPath $hostTmp -Destination $hostFinal -Force
        # kiem LAI tep da chep (hash + chu ky) TRUOC khi chay lan dau
        if (-not (Test-CodexExe $final)) { Stop-With 3 'tep codex.exe da chep khong khop hash/chu ky' }
        Assert-CodeModeHost $hostFinal
        $r = Invoke-Capture $final '--version' 30 @{ CODEX_HOME = (Join-Path $tmp 'home') }
        if ($r.Rc -ne 0 -or $r.Out -notmatch ('(^|\s)' + [regex]::Escape($CodexVer) + '(\s|$)')) { Stop-With 4 ('codex --version khong ra ' + $CodexVer) }
        $made = $null
        Write-Output ('Da cai Codex CLI ' + $CodexVer)
    } finally {
        if ($made) { Remove-Quiet $made }
        Remove-Quiet $tmp
    }
}

function Install-Agy([string]$Cli) {
    $tmp = New-Tmp
    $made = $null
    try {
        # R1: cau hinh Antigravity cap may -> khong chay agy (ma 4), khong tao cli\agy
        if (Test-AgyMachineConfig) { Stop-With 4 'may co cau hinh Antigravity cap may (%ProgramData%\Antigravity): khong chay agy' }
        $dl = Join-Path $tmp $AgyLeaf
        Get-Pinned $AgyUrl $AgyLeaf $dl $AgyBytes
        if ((Get-Sha512Hex $dl) -ne $AgySha512) { Stop-With 3 'SHA-512 agy sai - KHONG chay' }
        if ((Get-Sha256 $dl) -ne $AgySha256) { Stop-With 3 'SHA-256 agy sai - KHONG chay' }
        if (-not (Test-Signed $dl $AgySigner)) { Stop-With 3 'agy: chu ky khong phai Google LLC - KHONG chay' }
        $dir = Join-Path $Cli 'agy'
        if (Test-Path -LiteralPath $dir) { if ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { Stop-With 5 'thu muc agy la lien ket' } }
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $made = $dir
        $final = Join-Path $dir 'agy.exe'
        Copy-Item -LiteralPath $dl -Destination $final -Force
        # kiem LAI tep da chep (hash + chu ky) TRUOC khi chay lan dau
        if ((Get-Sha256 $final) -ne $AgySha256 -or (Get-Sha512Hex $final) -ne $AgySha512 -or -not (Test-Signed $final $AgySigner)) { Stop-With 3 'agy.exe da chep khong khop hash/chu ky' }
        # CHI chay --version (khong bao gio install / update / install.ps1)
        $r = Invoke-CaptureAgy $final '--version' 30 $tmp
        if ($r.Rc -ne 0 -or $r.Out -notmatch ('(^|\s)' + [regex]::Escape($AgyVer) + '(\s|$)')) { Stop-With 4 ('agy --version khong ra ' + $AgyVer) }
        $made = $null
        # nang cap tu 3.2.x: Gemini CLI + Node khong con dung
        Remove-Quiet (Join-Path $Cli 'node'); Remove-Quiet (Join-Path $Cli 'gemini')
        Write-Output ('Da cai Antigravity CLI ' + $AgyVer)
    } finally {
        if ($made) { Remove-Quiet $made }
        Remove-Quiet $tmp
    }
}

# <app>\cli\codex\codex.exe -> <app>\codex-home; khac bo cuc -> $null
function Get-CodexHome([string]$Exe) {
    $e = [IO.Path]::GetFullPath($Exe)
    $d1 = [IO.Path]::GetDirectoryName($e); $d2 = if ($d1) { [IO.Path]::GetDirectoryName($d1) } else { $null }
    if ($e -notlike '*\cli\codex\codex.exe' -or -not $d2) { return $null }
    $app = [IO.Path]::GetDirectoryName($d2)
    if (-not $app) { return $null }
    return (Join-Path $app 'codex-home')
}

$rc = 5
try {
    if ($Mode -eq 'status-codex') {
        $rc = 2
        if (-not [string]::IsNullOrEmpty($Path) -and [IO.Path]::IsPathRooted($Path) -and (Test-Path -LiteralPath $Path -PathType Leaf)) {
            $home1 = Get-CodexHome $Path
            if ($home1 -and -not (Test-CodexMachineConfig) -and (Test-CodexExe $Path)) {
                # file store: auth.json cua home rieng (khop config.toml cua palette); chi ma thoat, khong in
                $r = Invoke-Capture $Path '-c "cli_auth_credentials_store=\"file\"" login status' 15 @{ CODEX_HOME = $home1 }
                if ($r.Rc -eq 0) { $rc = 0 } elseif ($r.Rc -gt 0) { $rc = 1 }
            }
        }
    } elseif ($Mode -eq 'login-codex') {
        $cli = Test-CliDest $Dest
        $exe = Join-Path $cli 'codex\codex.exe'
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { Stop-With 4 'chua cai Codex CLI' }
        if (-not (Test-CodexExe $exe)) { Stop-With 3 'codex.exe: SHA-256 hoac chu ky khong dung - KHONG chay' }
        if (Test-CodexMachineConfig) { Stop-With 4 'may co cau hinh Codex cap may (%ProgramData%\OpenAI\Codex): khong chay codex' }
        $home1 = Get-CodexHome $exe
        Lock-Dir $home1
        $p = New-Object System.Diagnostics.Process
        $p.StartInfo.FileName = $exe
        $p.StartInfo.Arguments = '-c "cli_auth_credentials_store=\"file\"" login'
        $p.StartInfo.UseShellExecute = $false
        $drop = @(); foreach ($k in $p.StartInfo.EnvironmentVariables.Keys) { if ((Test-AuthVar ([string]$k)) -or (Test-ScrubVar ([string]$k))) { $drop += [string]$k } }
        foreach ($k in $drop) { $p.StartInfo.EnvironmentVariables.Remove($k) }
        $p.StartInfo.EnvironmentVariables['CODEX_HOME'] = $home1
        [void]$p.Start()
        if (-not $p.WaitForExit(600000)) { try { $p.Kill() } catch { }; Stop-With 4 'dang nhap Codex qua 10 phut' }
        $rc = $(if ($p.ExitCode -eq 0) { 0 } else { 4 })
    } else {
        $cli = Test-CliDest $Dest
        if ($Mode -eq 'install-codex') { Install-Codex $cli } else { Install-Agy $cli }
        $rc = 0
    }
} catch {
    $m = $_.Exception.Message
    if ($Mode -eq 'status-codex') { $rc = 2 }
    elseif ($m -match '^E([0-9]):(.*)$') { $rc = [int]$Matches[1]; Write-Output ('loi: ' + $Matches[2]) }
    else { $rc = 5; Write-Output ('loi: ' + $m) }
}
exit $rc
