Put uSync.Portal .nupkg files here to build the image from them instead of nuget.org: the
release workflow copies in the packages it just built, and for a local test copy in a local
pack (scripts/Pack-Local.ps1). The .nupkg files are git-ignored.
