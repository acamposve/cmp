#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
dotnet sln add --in-root tests/buildingblocks/Cmp.BuildingBlocks.Tests/Cmp.BuildingBlocks.Tests.csproj
