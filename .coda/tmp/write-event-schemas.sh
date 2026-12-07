#!/usr/bin/env bash
# W0-T5: escribe los 11 JSON Schema de payload v1 (Doc 10 §3) en contracts/events/v1/.
cd "$(dirname "$0")/../.." || exit 1
D="contracts/events/v1"

cat > "$D/UserDeactivated.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/UserDeactivated.v1.json",
  "title": "UserDeactivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["userId", "deactivatedAt", "reason"],
  "properties": {
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 del Principal de Identidad Global (sin PII, Sección 14)." },
    "deactivatedAt": { "type": "string", "format": "date-time", "description": "UTC ISO 8601." },
    "reason": { "type": "string", "description": "Motivo administrativo registrado (sin PII)." }
  }
}
EOF

cat > "$D/UserRoleChanged.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/UserRoleChanged.v1.json",
  "title": "UserRoleChanged payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "userId", "membershipId", "changeType", "occurredAt"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 (sin PII)." },
    "membershipId": { "type": "string", "format": "uuid" },
    "changeType": {
      "type": "string",
      "enum": ["RoleAssigned", "RoleRemoved", "OverrideAdded", "OverrideRevoked", "RolePermissionsChanged"],
      "description": "Doc 05, Sección 4.3."
    },
    "permissionKey": { "type": "string", "description": "Presente en cambios de override: <product_code>.<module_code>.<action>." },
    "effect": { "type": "string", "enum": ["Allow", "Deny"], "description": "Presente en OverrideAdded/OverrideRevoked." },
    "occurredAt": { "type": "string", "format": "date-time" }
  }
}
EOF

cat > "$D/MembershipSuspended.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/MembershipSuspended.v1.json",
  "title": "MembershipSuspended payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "userId", "membershipId", "suspendedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 (sin PII)." },
    "membershipId": { "type": "string", "format": "uuid" },
    "suspendedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string" }
  }
}
EOF

cat > "$D/SessionRevoked.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/SessionRevoked.v1.json",
  "title": "SessionRevoked payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["userId", "sessionId", "revokedAt", "reason"],
  "properties": {
    "userId": { "type": "string", "format": "uuid", "description": "UserId UUID v7 (sin PII)." },
    "sessionId": { "type": "string", "format": "uuid", "description": "Sesión base global revocada (Doc 04, Sección 6.3)." },
    "revokedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "enum": ["Logout", "TokenTheftDetected", "UserDeactivated", "AdministrativeRevocation", "PasswordChanged"] }
  }
}
EOF

cat > "$D/LicenseActivated.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/LicenseActivated.v1.json",
  "title": "LicenseActivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "licenseId", "moduleId", "subscriptionId", "coverageStartAt", "coverageEndAt"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "licenseId": { "type": "string", "format": "uuid" },
    "subscriptionId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": "string", "format": "uuid" },
    "coverageStartAt": { "type": "string", "format": "date-time" },
    "coverageEndAt": { "type": "string", "format": "date-time" }
  }
}
EOF

cat > "$D/LicenseSuspended.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/LicenseSuspended.v1.json",
  "title": "LicenseSuspended payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "licenseId", "moduleId", "suspendedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "licenseId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": "string", "format": "uuid" },
    "suspendedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "enum": ["DelinquencyGraceExpired", "CompanySuspension", "InvoiceVoidedCoverageGap", "CommercialRetirement", "AdministrativeRevocation"] }
  }
}
EOF

cat > "$D/SubscriptionRenewed.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/SubscriptionRenewed.v1.json",
  "title": "SubscriptionRenewed payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "subscriptionId", "moduleId", "newCoverageStartAt", "newCoverageEndAt"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "subscriptionId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": "string", "format": "uuid" },
    "newCoverageStartAt": { "type": "string", "format": "date-time" },
    "newCoverageEndAt": { "type": "string", "format": "date-time" },
    "invoiceId": { "type": ["string", "null"], "format": "uuid", "description": "Factura de renovación asociada (lógica, sin FK, Doc 02 R8)." }
  }
}
EOF

cat > "$D/CompanySuspended.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/CompanySuspended.v1.json",
  "title": "CompanySuspended payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "suspendedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "suspendedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "enum": ["DelinquencyThresholdExceeded", "AdministrativeSuspension"] },
    "overdueUnpaidInvoices": { "type": "integer", "minimum": 2, "description": "Cantidad de facturas vencidas e impagas al momento de la suspensión (Sección 10.2)." }
  }
}
EOF

cat > "$D/CompanyReactivated.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/CompanyReactivated.v1.json",
  "title": "CompanyReactivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "reactivatedAt", "cause"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "reactivatedAt": { "type": "string", "format": "date-time" },
    "cause": { "type": "string", "enum": ["DelinquencyRegularized", "AdministrativeReactivation"] }
  }
}
EOF

cat > "$D/CompanyDeactivated.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/CompanyDeactivated.v1.json",
  "title": "CompanyDeactivated payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["companyId", "deactivatedAt", "reason"],
  "properties": {
    "companyId": { "type": "string", "format": "uuid" },
    "deactivatedAt": { "type": "string", "format": "date-time" },
    "reason": { "type": "string", "description": "Motivo administrativo (sin PII)." }
  }
}
EOF

cat > "$D/ProductModuleChanged.v1.json" <<'EOF'
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "$id": "https://cmp.example.com/schemas/events/v1/ProductModuleChanged.v1.json",
  "title": "ProductModuleChanged payload v1",
  "type": "object",
  "additionalProperties": false,
  "required": ["entityType", "productId", "changeType", "occurredAt"],
  "properties": {
    "entityType": { "type": "string", "enum": ["Product", "Module"] },
    "productId": { "type": "string", "format": "uuid" },
    "moduleId": { "type": ["string", "null"], "format": "uuid", "description": "Nulo cuando entityType = Product." },
    "changeType": { "type": "string", "enum": ["Registered", "Retired", "CapabilitiesChanged"] },
    "occurredAt": { "type": "string", "format": "date-time" }
  }
}
EOF

echo "11 schemas written: $(ls "$D"/*.v1.json | wc -l) files"
