#!/usr/bin/env bash
# W0-T4: corrige las rutas relativas de Cmp.ArchitectureTests.csproj (3 niveles).
cd "$(dirname "$0")/../.." || exit 1
sed -i 's|Include="\\.\\.\\\\src\\\\|Include="..\\..\\..\\src\\|g' tests/architecture/Cmp.ArchitectureTests/Cmp.ArchitectureTests.csproj
grep -c 'Include="..\\..\\..\\src' tests/architecture/Cmp.ArchitectureTests/Cmp.ArchitectureTests.csproj
