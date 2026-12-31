<#
.SYNOPSIS
  Adds the section of a new version to CHANGELOG.md.

.DESCRIPTION
  Inserts the text of -SectionPath (from build-whats-new.ps1) before the
  first "## v" heading, so the newest version comes first, after the
  introduction. Changes nothing when the file already has a section for
  -Version, so a rerun of the release does not add a second copy, and when
  there is no CHANGELOG.md. Keeps the line endings the file has.

  Prints "changed" when it wrote the file and "unchanged" otherwise.
#>
param(
  [Parameter(Mandatory)] [string] $ChangelogPath,
  [Parameter(Mandatory)] [string] $SectionPath,
  [Parameter(Mandatory)] [string] $Version
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $ChangelogPath)) {
  Write-Host "No $ChangelogPath, nothing to add to."
  return "unchanged"
}

$changelog = [IO.File]::ReadAllText((Resolve-Path $ChangelogPath))
$newline = if ($changelog.Contains("`r`n")) { "`r`n" } else { "`n" }
$text = $changelog -replace "`r`n", "`n"

$version = $Version -replace '^v', ''
if ($text -match "(?m)^## v$([regex]::Escape($version))(\s|$)") {
  Write-Host "$ChangelogPath already has v$version."
  return "unchanged"
}

$section = ([IO.File]::ReadAllText((Resolve-Path $SectionPath)) -replace "`r`n", "`n").Trim() + "`n`n"
$first = [regex]::Match($text, '(?m)^## v')
$text = if ($first.Success) {
  $text.Insert($first.Index, $section)
} else {
  $text.TrimEnd() + "`n`n" + $section.TrimEnd() + "`n"
}

[IO.File]::WriteAllText((Resolve-Path $ChangelogPath), ($text -replace "`n", $newline), (New-Object System.Text.UTF8Encoding $false))
Write-Host "Added v$version to $ChangelogPath."
return "changed"
