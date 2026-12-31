<#
.SYNOPSIS
  Builds the "What's new" list for a release from the issues it closes.

.DESCRIPTION
  Takes the pull requests merged between the previous tag and -Tag, and the
  issues each one closes. Every issue becomes one item. An issue with a
  "## Release note" section gives its title in bold and then that text. An
  issue without one gives the title of the pull request that closed it.
  Pull requests that close no issue, such as version bumps, are left out.

  Writes the GitHub Release body to -ReleaseNotesPath, and a copy of
  -ReadmePath with a "What's new" section to -OverviewPath for the
  Marketplace page, and the section for CHANGELOG.md to
  -ChangelogSectionPath. Needs `git` with the tags fetched and `gh` signed in
  (GH_TOKEN in a workflow).
#>
param(
  [Parameter(Mandatory)] [string] $Repository,
  [Parameter(Mandatory)] [string] $Tag,
  [string] $PreviousTag,
  [string] $ReadmePath = "README.md",
  [string] $OverviewPath = "marketplace-overview.md",
  [string] $ReleaseNotesPath = "release-notes.md",
  [string] $ChangelogSectionPath = "changelog-section.md"
)

$ErrorActionPreference = "Stop"
# gh prints UTF-8; without this, titles with characters such as an em dash
# are decoded with the console code page of the runner.
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
$version = $Tag -replace '^v', ''

if (-not $PreviousTag) {
  # The nearest tag before this one. With none, the list covers all history.
  try { $PreviousTag = git describe --tags --abbrev=0 "$Tag^" 2>$null } catch { $PreviousTag = $null }
  if ($LASTEXITCODE -ne 0) { $PreviousTag = $null }
}

# Commits on the main line only: a merged pull request is one merge commit, or
# one squashed commit. Oldest first, so the list follows the order of merging.
$range = if ($PreviousTag) { "$PreviousTag..$Tag" } else { $Tag }
$commits = @(git log --first-parent --reverse --format=%H $range)
if ($LASTEXITCODE -ne 0) { throw "git log $range failed" }
Write-Host "Commits in $range on the main line: $($commits.Count)"

$owner, $name = $Repository.Split('/')
$issues = [ordered]@{}

for ($i = 0; $i -lt $commits.Count; $i += 25) {
  $batch = $commits[$i..([Math]::Min($i + 24, $commits.Count - 1))]
  $fields = for ($j = 0; $j -lt $batch.Count; $j++) {
    "c${j}: object(oid: `"$($batch[$j])`") { ... on Commit { associatedPullRequests(first: 5) { nodes { number title merged baseRefName closingIssuesReferences(first: 20) { nodes { number title body url repository { nameWithOwner } labels(first: 20) { nodes { name } } } } } } } }"
  }
  $query = "query { repository(owner: `"$owner`", name: `"$name`") { defaultBranchRef { name } $($fields -join ' ') } }"
  # The query goes in a file: Windows PowerShell 5.1 breaks the quotes in it
  # when it passes them as an argument.
  $request = [IO.Path]::GetTempFileName()
  [IO.File]::WriteAllText($request, (@{ query = $query } | ConvertTo-Json -Compress))
  $json = gh api graphql --input $request
  $exit = $LASTEXITCODE
  Remove-Item $request
  if ($exit -ne 0) { throw "GitHub GraphQL query failed" }
  $repo = ($json | ConvertFrom-Json).data.repository

  for ($j = 0; $j -lt $batch.Count; $j++) {
    $commit = $repo."c$j"
    if (-not $commit) { continue }
    foreach ($pr in $commit.associatedPullRequests.nodes) {
      if (-not $pr.merged -or $pr.baseRefName -ne $repo.defaultBranchRef.name) { continue }
      foreach ($issue in $pr.closingIssuesReferences.nodes) {
        if ($issue.repository.nameWithOwner -ne $Repository) { continue }
        # A string key: an [int] index on an ordered dictionary is a position.
        $key = "#$($issue.number)"
        if (-not $issues.Contains($key)) {
          $issue | Add-Member -NotePropertyName pullRequestTitle -NotePropertyValue $pr.title
          $issues[$key] = $issue
        }
      }
    }
  }
}
Write-Host "Issues closed in this version: $($issues.Count)"

$usedPullRequestTitles = @{}

function Format-Item($issue) {
  # The section runs to the next heading of the same or a higher level.
  $note = $null
  $body = ($issue.body -replace "`r`n", "`n")
  if ($body -match '(?ms)^##[ \t]+Release note[ \t]*\n(.*?)(?=^#{1,2}[ \t]|\z)') {
    $note = $Matches[1].Trim()
  }

  # Without a release note, the pull request title says what changed for the
  # user; a bug's issue title often describes the problem instead. When one
  # pull request closes several such issues, only the first takes its title.
  $title = $issue.title
  if (-not $note -and $issue.pullRequestTitle -and -not $usedPullRequestTitles.ContainsKey($issue.pullRequestTitle)) {
    $title = $issue.pullRequestTitle
    $usedPullRequestTitles[$title] = $true
  }
  $title = $title.Trim() -replace '[.\s]+$', ''
  $item = "- **$title.**"

  if ($note) {
    # Indent the lines after the first so they stay inside the list item.
    $lines = $note -split "`n"
    $item += " " + $lines[0]
    if ($lines.Count -gt 1) {
      $item += "`n" + (($lines[1..($lines.Count - 1)] | ForEach-Object { if ($_.Trim()) { "  $_" } else { "" } }) -join "`n")
    }
  }
  return "$item ([#$($issue.number)]($($issue.url)))"
}

$all = @($issues.Values)
$labelled = $all | Where-Object { $_.labels.nodes.name -contains 'enhancement' -or $_.labels.nodes.name -contains 'bug' }

$sections = @()
if (-not $all) {
  $sections += "- Minor improvements and fixes."
} elseif (-not $labelled) {
  $sections += ($all | ForEach-Object { Format-Item $_ }) -join "`n"
} else {
  $new = @($all | Where-Object { $_.labels.nodes.name -contains 'enhancement' })
  $fixes = @($all | Where-Object { $_.labels.nodes.name -contains 'bug' -and $_.labels.nodes.name -notcontains 'enhancement' })
  $other = @($all | Where-Object { $_.labels.nodes.name -notcontains 'enhancement' -and $_.labels.nodes.name -notcontains 'bug' })
  foreach ($group in @(@{ Name = 'New'; Items = $new }, @{ Name = 'Fixes'; Items = $fixes }, @{ Name = 'Other changes'; Items = $other })) {
    if ($group.Items.Count) {
      $sections += "### $($group.Name)`n`n" + (($group.Items | ForEach-Object { Format-Item $_ }) -join "`n")
    }
  }
}
$whatsNew = $sections -join "`n`n"

$utf8 = New-Object System.Text.UTF8Encoding $false

$releaseNotes = @(
  "## VsAgentic v$version"
  ""
  $whatsNew
  ""
  "### Links"
  ""
  "- [Install from VS Marketplace](https://marketplace.visualstudio.com/items?itemName=adospace.VsAgentic)"
  ""
  "> **Note:** If you see a persistent update banner after upgrading, uninstall the extension, restart Visual Studio, and reinstall from the Marketplace."
) -join "`n"
[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location).Path, $ReleaseNotesPath),$releaseNotes + "`n", $utf8)

# On the Marketplace page the section goes after the README's first section,
# so a new visitor still reads what VsAgentic is before what changed.
$readme = [IO.File]::ReadAllText((Resolve-Path $ReadmePath)) -replace "`r`n", "`n"
# The emoji is built from its code point so that this file stays ASCII and
# reads the same in Windows PowerShell 5.1.
$section = "## $([char]::ConvertFromUtf32(0x1F195)) What's new in v$version`n`n" + ($whatsNew -replace '(?m)^### ', '#### ') + "`n`n"
$headings = [regex]::Matches($readme, '(?m)^## ')
$overview = if ($headings.Count -ge 2) {
  $readme.Insert($headings[1].Index, $section)
} else {
  $readme.TrimEnd() + "`n`n" + $section
}
[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location).Path, $OverviewPath),$overview, $utf8)

# The section for CHANGELOG.md, in the shape of the sections already there:
# "## v3.16.0 — 2026-12-20" (an em dash), dated the day of the release.
$date = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
$changelogSection = "## v$version $([char]0x2014) $date`n`n$whatsNew`n"
[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location).Path, $ChangelogSectionPath), $changelogSection, $utf8)

Write-Host $releaseNotes
