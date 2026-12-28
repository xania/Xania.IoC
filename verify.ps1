$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $mapper = git submodule status --recursive -- external/ObjectMapper
    if ($LASTEXITCODE -ne 0 -or !$mapper -or ($mapper -match '^[+U-]')) {
        throw 'ObjectMapper must be checked out at the pinned revision. Run git submodule update --init --recursive.'
    }

    dotnet build Xania.IoC.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    dotnet test Xania.IoC.slnx -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
finally {
    Pop-Location
}
