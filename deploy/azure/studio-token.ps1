# Gives Bassia Studio a service token of its own, in Key Vault (Windows): see studio-token.sh.
#   ./deploy/azure/studio-token.ps1 -Server <server_url> -Vault <key_vault>
param(
	[Parameter(Mandatory)][string]$Server,
	[Parameter(Mandatory)][string]$Vault,
	[int]$WaitSeconds = 600
)
$ErrorActionPreference = 'Stop'

function Get-Secret([string]$Name) {
	$value = az keyvault secret show --vault-name $Vault --name $Name --query value -o tsv
	if ($LASTEXITCODE) { throw "studio-token: cannot read $Name from $Vault" }
	"$value".Trim()
}

# Status (0: no answer) and Body of a call to the server's API.
function Invoke-Api([string]$Token, [string]$Path, $Json) {
	$call = @{ Uri = "$Server/api/v1/$Path"; Headers = @{ Authorization = "Bearer $Token" }; TimeoutSec = 30 }
	if ($Json) { $call += @{ Method = 'Post'; ContentType = 'application/json'; Body = (ConvertTo-Json $Json -Compress) } }
	try { @{ Status = 200; Body = (Invoke-RestMethod @call) } }
	catch {
		$response = $_.Exception.Response
		@{ Status = $(if ($response) { [int]$response.StatusCode } else { 0 }); Body = $null }
	}
}

$admin = Get-Secret 'server-token'
$stored = Get-Secret 'studio-token'

# A server just created or updated takes a while to answer.
$deadline = (Get-Date).AddSeconds($WaitSeconds)
while (($reply = Invoke-Api $admin 'whoami').Status -ne 200) {
	if ((Get-Date) -ge $deadline) { throw "studio-token: $Server does not answer with the token in server-token (last status: $($reply.Status))" }
	Start-Sleep -Seconds 5
}

if ($stored -cmatch '^bst_[0-9a-f]+_[0-9a-f]+$') {
	$reply = Invoke-Api $stored 'whoami'
	if ($reply.Status -eq 200 -and $reply.Body.role -eq 'service') {
		Write-Host 'studio-token: the stored token works; kept'
		return
	}
	if ($reply.Status -eq 200) { Write-Host 'studio-token: the stored token is not a service token; replacing it' }
	elseif ($reply.Status -eq 401) { Write-Host 'studio-token: the stored token is revoked or unknown to the server; replacing it' }
	else { throw "studio-token: cannot tell whether the stored token works (status $($reply.Status)); nothing was changed" }
}

$reply = Invoke-Api $admin 'tokens/issue' @{ user = 'studio'; role = 'service'; label = 'Bassia Studio (deploy/azure)'; expires_days = 0 }
if ($reply.Status -ne 200) { throw "studio-token: the server did not issue a token (status $($reply.Status))" }
$id = $reply.Body.info.id
$isStored = $false
$file = [IO.Path]::GetTempFileName()
try {
	[IO.File]::WriteAllText($file, $reply.Body.token)
	az keyvault secret set --vault-name $Vault --name studio-token --file $file --encoding utf-8 -o none
	if ($LASTEXITCODE) { throw 'studio-token: Key Vault did not take the token' }
	$isStored = $true
	Write-Host "studio-token: issued token $id for Studio and stored it in $Vault"
}
finally {
	Remove-Item -LiteralPath $file -Force
	if (-not $isStored) {
		$revoked = Invoke-Api $admin 'tokens/revoke' @{ id = $id }
		if ($revoked.Status -eq 200) { Write-Warning "studio-token: token $id was not stored, so it was revoked" }
		else { Write-Warning "studio-token: token $id was not stored and could not be revoked (status $($revoked.Status)): run 'bassia token revoke $id'" }
	}
}
