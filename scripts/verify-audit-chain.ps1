# ============================================================================
# scripts/verify-audit-chain.ps1 — Verificación fuera de banda de la cadena
# criptográfica de auditoría (Doc 11 §4.3, Sección 19.3; I17).
#
# Recorre cmp_audit.audit_entries desde el génesis (o -FromSequence) y
# recalcula cada EntryHash con la MISMA serialización canónica del Doc 11 §2.3
# usada por AuditChainVerificationJob (regla 4: divergencia detectada en CI con
# vectores fijos U9). La verificación corre fuera del proceso CMP con conexión
# directa de solo lectura, de modo que un compromiso del código de escritura no
# compromete la detección.
#
# Parámetros (Doc 11 §4.3):
#   -ConnectionString  Cadena de conexión PostgreSQL (solo lectura recomendada).
#   -FromSequence      Secuencia inicial (opcional; por defecto el génesis).
#   -ToSequence        Secuencia final (opcional; por defecto el máximo).
#   -FailOnGap         Tratar los saltos de secuencia como fallo bloqueante.
#   -OutputReport      Ruta del informe de texto a generar (opcional).
#
# Salida: informe con estado por ventana, primer bloque inválido (si existe) y
#         código de salida distinto de cero ante cualquier rotura (integrable
#         en CI/CD y en el runbook de incidentes).
#
# Ejemplo:
#   ./scripts/verify-audit-chain.ps1 -ConnectionString "Host=localhost;..." -OutputReport chain-report.txt
# ============================================================================

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $ConnectionString,

    [Parameter(Mandatory = $false)]
    [long] $FromSequence = 0,

    [Parameter(Mandatory = $false)]
    [long] $ToSequence = 0,

    [Parameter(Mandatory = $false)]
    [switch] $FailOnGap,

    [Parameter(Mandatory = $false)]
    [string] $OutputReport
)

$ErrorActionPreference = 'Stop'

$toolProject = Join-Path $PSScriptRoot 'audit-chain-verifier' 'audit-chain-verifier.csproj'

if (-not (Test-Path $toolProject)) {
    Write-Error "No se encontró el proyecto verificador: $toolProject"
    exit 3
}

$toolArgs = @('run', '--project', $toolProject, '--', '--connection-string', $ConnectionString)
if ($FromSequence -gt 0) { $toolArgs += @('--from-sequence', $FromSequence) }
if ($ToSequence -gt 0) { $toolArgs += @('--to-sequence', $ToSequence) }
if ($FailOnGap) { $toolArgs += '--fail-on-gap' }
if ($OutputReport) { $toolArgs += @('--output-report', $OutputReport) }

Write-Host 'AUDIT-CHAIN-VERIFY: ejecutando verificación fuera de banda (Doc 11 §4.3)...'

& dotnet @toolArgs
$exitCode = $LASTEXITCODE

switch ($exitCode) {
    0 { Write-Host 'AUDIT-CHAIN-VERIFY: cadena íntegra (GREEN).' }
    2 { Write-Host 'AUDIT-CHAIN-VERIFY: CADENA ROTA — tampering o salto de secuencia detectado.' }
    default { Write-Host 'AUDIT-CHAIN-VERIFY: error de ejecución (revisar conexión/argumentos).' }
}

exit $exitCode
