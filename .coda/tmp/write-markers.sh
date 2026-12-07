#!/usr/bin/env bash
# W0-T4: convierte los placeholders de los 64 proyectos de módulos en marcadores
# de ensamblado con namespace canónico, para que NetArchTest tenga tipos reales
# que evaluar por capa (Doc 01 §4.5).
cd "$(dirname "$0")/../.." || exit 1

MODULES="Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration"
LAYERS="Domain Application Infrastructure PublicApi"

for m in $MODULES; do
  for l in $LAYERS; do
    f="src/modules/$m/Cmp.Modules.$m.$l/Placeholder.cs"
    cat > "$f" <<EOF
// Placeholder — se implementa según el Tracker (Wave 1-4).

namespace Cmp.Modules.$m.$l;

/// <summary>Marcador de ensamblado para las pruebas de arquitectura (Doc 01 §4.5).</summary>
public static class ${m}${l}Marker
{
}
EOF
  done
done
echo "markers written"
