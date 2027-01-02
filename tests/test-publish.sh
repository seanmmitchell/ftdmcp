#!/usr/bin/env bash
set -euo pipefail
script="$(cd "$(dirname "$0")"/.. && pwd)/.github/scripts/publish.sh"
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
cd "$tmp"
export GITHUB_REPOSITORY=owner/project GITHUB_SHA=tested GH_TOKEN=publisher POLICY_TOKEN=reader
export TAG=v1.2.3-rc1
cat > gh <<'MOCK'
#!/usr/bin/env bash
set -euo pipefail
echo "$*" >> calls
if [[ $1 == api && $2 == repos/owner/project/immutable-releases ]]; then
  [[ $GH_TOKEN == reader ]]
  echo "${ENABLED-true}"
  exit
fi
[[ $GH_TOKEN == publisher ]]
case "$1 $2" in
  "api repos/owner/project/commits/refs/tags/$TAG") echo "${COMMIT-tested}" ;;
  "api repos/owner/project/releases/tags/$TAG") echo "${IMMUTABLE-true}" ;;
  'release create') [[ $3 == "$TAG" ]] ;;
  'release verify') [[ $3 == "$TAG" && ${BAD-} != release ]] ;;
  'release verify-asset') [[ $3 == "$TAG" && -s $4 && $4 != "${BAD-}" ]] ;;
  *) exit 1 ;;
esac
MOCK
chmod +x gh
printf '#!/usr/bin/env bash\nexit 0\n' > sleep
chmod +x sleep
export PATH="$tmp:$PATH"
prepare() {
  for file in "FtdMcp-${TAG#v}-win-x64.zip" ftdmcp.exe Install.ps1 LICENSE; do
    echo "$file" > "$file"
    sha256sum "$file" > "$file.sha256"
  done
  : > calls
}
reject() {
  : > calls
  if bash "$script"; then echo "Unexpected publish success" >&2; exit 1; fi
}
prepare
ENABLED=false reject
! grep -q 'release create' calls || exit 1
COMMIT=moved reject
! grep -q 'release create' calls || exit 1
echo changed >> ftdmcp.exe
reject
[[ ! -s calls ]]
prepare
IMMUTABLE=false reject
BAD=release reject
BAD=Install.ps1 reject
prepare
bash "$script"
grep -q '^release create .* --prerelease --latest=false' calls
[[ $(grep -c '^release verify-asset ' calls) == 4 ]]
TAG=v1.2.3
prepare
bash "$script"
grep -q '^release create v1.2.3 FtdMcp-1.2.3-win-x64.zip FtdMcp-1.2.3-win-x64.zip.sha256 ftdmcp.exe ftdmcp.exe.sha256 Install.ps1 Install.ps1.sha256 LICENSE LICENSE.sha256 --repo owner/project --verify-tag' calls
if grep -q -- '--prerelease' calls; then exit 1; fi
echo 'Release publication checks passed.'
