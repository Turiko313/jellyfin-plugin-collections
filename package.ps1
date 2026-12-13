$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    dotnet build src/Jellyfin.Plugin.CollectionsAudit.csproj -c Release
    if($LASTEXITCODE){throw 'Compilation impossible.'}
    $dll='src/bin/Release/net10.0/Jellyfin.Plugin.CollectionsAudit.dll'
    $meta=Get-Content meta.json -Raw | ConvertFrom-Json
    if([Reflection.AssemblyName]::GetAssemblyName((Resolve-Path $dll).Path).Version.ToString() -ne $meta.version) {throw 'Version incohérente.'}
    $out=(New-Item -ItemType Directory -Force artifacts).FullName
    $zip=Join-Path $out "CollectionsAudit-$([version]::Parse($meta.version).ToString(3)).zip"
    Compress-Archive -LiteralPath $dll,'meta.json' -DestinationPath $zip -Force
    $old=@()
    if(Test-Path manifest.json) {
        $old=@((Get-Content manifest.json -Raw | ConvertFrom-Json)[0].versions | Where-Object version -ne $meta.version)
    }
    $version=([version]$meta.version).ToString(3)
    $item=[ordered]@{
        guid=$meta.guid; name=$meta.name; description=$meta.description; overview=$meta.overview
        owner=$meta.owner; category=$meta.category
        versions=@([ordered]@{
            version=$meta.version; changelog=$meta.changelog; targetAbi=$meta.targetAbi
            sourceUrl="https://github.com/Turiko313/jellyfin-plugin-collections/releases/download/v$version/CollectionsAudit-$version.zip"
            checksum=(Get-FileHash $zip -Algorithm MD5).Hash.ToLowerInvariant()
            timestamp=$meta.timestamp
        })+$old
    }
    ConvertTo-Json -InputObject @($item) -Depth 6 | Set-Content -LiteralPath manifest.json -Encoding utf8NoBOM
    $sha=(Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sha  $(Split-Path $zip -Leaf)" | Set-Content "$out/SHA256SUMS" -Encoding ascii
    Write-Output "Archive $version prête"
} finally { Pop-Location }
