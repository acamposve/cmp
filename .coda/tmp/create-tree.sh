#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."

mkdir -p src/frontend/src/{app,shared/{components,api,auth,i18n},types} src/frontend/public \
  contracts/openapi/{v1,rules} contracts/events/{v1,rules} \
  docs/{adr,domain,data-model,api,events,security,integrations,deployment,runbooks} \
  deploy/{compose,staging,production,migrations} scripts .github/workflows

for m in Companies Identity Authorization Products Modules Subscriptions BillingDocuments Licenses Integrations Events Audit Notifications Privacy Documents SecurityIncidents Administration; do
  mkdir -p "src/modules/$m/Cmp.Modules.$m.Domain" \
           "src/modules/$m/Cmp.Modules.$m.Application" \
           "src/modules/$m/Cmp.Modules.$m.Infrastructure" \
           "src/modules/$m/Cmp.Modules.$m.PublicApi" \
           "tests/modules/Cmp.Modules.$m.Tests"
done

mkdir -p src/buildingblocks/Cmp.BuildingBlocks.Domain \
         src/buildingblocks/Cmp.BuildingBlocks.Application \
         src/buildingblocks/Cmp.BuildingBlocks.Infrastructure \
         src/buildingblocks/Cmp.BuildingBlocks.Contracts \
         src/buildingblocks/Cmp.BuildingBlocks.EventContracts \
         src/api/Cmp.Api \
         src/worker/Cmp.Worker \
         tests/architecture/Cmp.ArchitectureTests \
         tests/integration/Cmp.IntegrationTests \
         tests/contracts/Cmp.ContractTests

echo "Tree created."
