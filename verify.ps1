$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $mapper = git submodule status --recursive -- external/ObjectMapper
    if ($LASTEXITCODE -ne 0 -or !$mapper -or ($mapper -match '^[+U-]')) {
        throw 'ObjectMapper must be checked out at the pinned revision. Run git submodule update --init --recursive.'
    }

    dotnet restore Xania.IoC.slnx -p:Configuration=Release
    if ($LASTEXITCODE -ne 0) { throw 'Solution restore failed.' }
    dotnet build Xania.IoC.slnx -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    dotnet test Xania.IoC.slnx -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    $work = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
    try {
        $feed = Join-Path $work.FullName 'feed'
        foreach ($package in 'Xania.IoC', 'Xania.IoC.AspNetCore') {
            dotnet pack "src/$package/$package.csproj" -c Release --no-build -o $feed -p:PackageVersion=0.0.0-local
            if ($LASTEXITCODE -ne 0) { throw "Packing $package failed." }
        }

        # Build outside tests/ so the solution's test dependencies cannot satisfy a consumer.
        $config = Join-Path $work.FullName 'NuGet.Config'
        Copy-Item tests/PackageConsumption/NuGet.Config $config
        foreach ($consumer in 'Core', 'AspNetCore') {
            $directory = New-Item -ItemType Directory -Path (Join-Path $work.FullName $consumer)
            Copy-Item "tests/PackageConsumption/$consumer/*" $directory.FullName -Include *.cs,*.csproj
            $project = Join-Path $directory.FullName "$consumer.csproj"
            $cache = Join-Path $work.FullName "$consumer-packages"
            dotnet restore $project --configfile $config --packages $cache
            if ($LASTEXITCODE -ne 0) { throw "Restore failed for $consumer." }
            dotnet build $project -c Release --no-restore
            if ($LASTEXITCODE -ne 0) { throw "Build failed for $consumer." }

            # The libraries have no public types yet. Verify the actual compiler inputs,
            # including the transitive core dependency and any framework fallback.
            $assets = Get-Content (Join-Path $directory.FullName 'obj/project.assets.json') -Raw | ConvertFrom-Json
            $frameworks = if ($consumer -eq 'Core') { 'netstandard2.0', 'net10.0' } else { 'net10.0' }
            $packages = if ($consumer -eq 'Core') { 'Xania.IoC' } else { 'Xania.IoC', 'Xania.IoC.AspNetCore' }
            foreach ($framework in $frameworks) {
                foreach ($package in $packages) {
                    $path = "lib/$framework/$package.dll"
                    if (!$assets.targets.$framework."$package/0.0.0-local".compile.$path) {
                        throw "$consumer did not resolve $path from the local package."
                    }
                }
            }
            dotnet run --project $project -c Release -f net10.0 --no-build
            if ($LASTEXITCODE -ne 0) { throw "Execution failed for $consumer." }
        }
    }
    finally {
        Remove-Item -LiteralPath $work.FullName -Recurse -Force
    }
}
finally {
    Pop-Location
}
