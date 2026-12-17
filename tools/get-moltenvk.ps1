#!/usr/bin/env pwsh
# Fetches MoltenVK, which the iOS host draws through, into external/MoltenVK (git-ignored): Khronos's own release, held to
# the hash GitHub gives for it. Does nothing when that version is already there.
$ErrorActionPreference = 'Stop'

$version = '1.4.2'
$sha256 = '562a15a29bc358446a56a4091c5f7e08f604184187c1d34f712148b61ef17276'
$url = "https://github.com/KhronosGroup/MoltenVK/releases/download/v$version/MoltenVK-all.tar"

$target = Join-Path $PSScriptRoot '..' 'external' 'MoltenVK'
$stamp = Join-Path $target 'version.txt'
if ((Test-Path $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $version) {
	Write-Host "MoltenVK $version is already in $target"
	return
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) "kaldra-moltenvk-$([guid]::NewGuid())"
New-Item -ItemType Directory $work | Out-Null
try {
	$tar = Join-Path $work 'MoltenVK-all.tar'
	Invoke-WebRequest $url -OutFile $tar
	$actual = (Get-FileHash $tar -Algorithm SHA256).Hash
	if ($actual -ne $sha256) { throw "MoltenVK-all.tar's SHA-256 is $actual, not $sha256." }

	# The framework for a device and for the simulator. The release has every other Apple platform in it too, whose
	# symbolic links Windows won't make.
	$framework = 'MoltenVK/MoltenVK/dynamic/MoltenVK.xcframework'
	# By relative name: GNU tar, which Git for Windows puts on the path, takes C:\... for a file on a host called C.
	Push-Location $work
	try { tar -xf 'MoltenVK-all.tar' 'MoltenVK/LICENSE' "$framework/Info.plist" "$framework/ios-arm64" "$framework/ios-arm64_x86_64-simulator" }
	finally { Pop-Location }
	if ($LASTEXITCODE -ne 0) { throw "tar failed ($LASTEXITCODE)." }

	if (Test-Path $target) { Remove-Item $target -Recurse -Force }
	New-Item -ItemType Directory $target | Out-Null
	Copy-Item (Join-Path $work 'MoltenVK/LICENSE') $target
	Copy-Item (Join-Path $work $framework) $target -Recurse
	Set-Content $stamp $version
	Write-Host "MoltenVK $version is in $target"
}
finally {
	Remove-Item $work -Recurse -Force
}
