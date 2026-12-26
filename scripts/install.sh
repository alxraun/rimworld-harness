#!/bin/sh
# parents: @.frostline/graph/m-distribution.xml
# Install or update RimWorldHarness from GitHub Releases. Needs only POSIX sh and curl.
#
#   curl -fsSL https://raw.githubusercontent.com/alxraun/rimworld-harness/main/scripts/install.sh | sh
#   sh install.sh [--version VERSION] [--install-dir DIR] [--repo OWNER/NAME] [--help]
#   sh install.sh --uninstall [--install-dir DIR]
#
# Re-running updates RWH; --version with an older tag downgrades. The download is
# verified with SHA-256 before it is ever executed and replaces the previous binary
# only after it reports the expected version. No sudo, no shell rc edits.
# Exit codes: 0 success, 1 failure, 2 invalid arguments.

set -u

REPO="${RWH_REPO:-alxraun/rimworld-harness}"
VERSION=""
INSTALL_DIR="${HOME}/.local/bin"
TOKEN="${GITHUB_TOKEN:-${GH_TOKEN:-}}"

# Reject line breaks before using the line-oriented POSIX ERE matcher.
check_repo() {
    case "$1" in
        *[!A-Za-z0-9._/-]*|./*|../*|*/.|*/..) return 1 ;;
    esac
    printf '%s\n' "$1" | LC_ALL=C grep -Eq '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$'
}

# Same SemVer subset as release.py (no build metadata).
check_tag() {
    case "$1" in ''|*[!A-Za-z0-9.-]*) return 1 ;; esac
    number='(0|[1-9][0-9]*)'
    ident="($number|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
    printf '%s\n' "$1" | LC_ALL=C grep -Eq "^v$number[.]$number[.]$number(-$ident([.]$ident)*)?$"
}

usage() {
    cat <<EOF
usage: sh install.sh [--version VERSION] [--install-dir DIR] [--repo OWNER/NAME]
       sh install.sh --uninstall [--install-dir DIR]

  --version VERSION   release tag to install (v0.1.0 or 0.1.0); default: latest stable
  --install-dir DIR   target directory, default \$HOME/.local/bin
  --repo OWNER/NAME   GitHub repository, default \$RWH_REPO or alxraun/rimworld-harness
  --uninstall         remove the rwh binary
  --help              this text

Re-running the installer updates RWH; an older --version downgrades.
GITHUB_TOKEN (or GH_TOKEN) gives access to a private repository.
EOF
}

err() { printf 'error: %s\n' "$*" >&2; exit 1; }
bad() { printf 'error: %s\n\n' "$*" >&2; usage >&2; exit 2; }

while [ $# -gt 0 ]; do
    case "$1" in
        --version)      [ $# -ge 2 ] || bad "$1 needs a value"; [ -n "$2" ] || bad "$1 needs a non-empty value"; VERSION="$2"; shift 2 ;;
        --version=*)    VERSION="${1#--version=}"; [ -n "$VERSION" ] || bad "$1 needs a non-empty value"; shift ;;
        --install-dir)  [ $# -ge 2 ] || bad "$1 needs a value"; INSTALL_DIR="$2"; shift 2 ;;
        --install-dir=*) INSTALL_DIR="${1#--install-dir=}"; shift ;;
        --repo)         [ $# -ge 2 ] || bad "$1 needs a value"; REPO="$2"; shift 2 ;;
        --repo=*)       REPO="${1#--repo=}"; shift ;;
        --uninstall)    UNINSTALL=true; shift ;;
        --help|-h)      usage; exit 0 ;;
        -*)             bad "unknown option $1" ;;
        *)              bad "unexpected argument $1" ;;
    esac
done

check_repo "$REPO" || bad "invalid repository (expected OWNER/NAME)"

# ---------------------------------------------------------------- uninstall
# The install directory may be shared with other tools. Keep it even when empty.
if [ "${UNINSTALL:-false}" = true ]; then
    [ -z "$VERSION" ] || bad "--uninstall takes no --version"
    case "$INSTALL_DIR" in /*) ;; *) INSTALL_DIR="$PWD/$INSTALL_DIR" ;; esac
    if [ -e "$INSTALL_DIR/rwh" ] || [ -e "$INSTALL_DIR/rwh.exe.old" ]; then
        rm -f "$INSTALL_DIR/rwh" "$INSTALL_DIR/rwh.exe.old" || err "cannot remove the binary in $INSTALL_DIR"
        printf 'Removed RimWorldHarness from %s\n' "$INSTALL_DIR"
        printf 'Project directories (.rwh/) were left untouched.\n'
    else
        printf 'No RimWorldHarness installation found in %s\n' "$INSTALL_DIR"
    fi
    exit 0
fi

# ---------------------------------------------------------------- platform and version
OS=$(uname -s) || err "uname failed"
ARCH=$(uname -m)
case "$OS" in
    Linux)  [ "$ARCH" = x86_64 ] || err "unsupported Linux architecture '$ARCH': RWH ships x86_64 (glibc) only"
            ASSET=rwh-linux-x64 ;;
    Darwin) case "$ARCH" in
                x86_64)         ASSET=rwh-osx-x64 ;;
                arm64|aarch64)  ASSET=rwh-osx-arm64 ;;
                *)              err "unsupported macOS architecture '$ARCH'" ;;
            esac ;;
    *)      err "unsupported operating system '$OS': RWH ships Linux x86_64, macOS x86_64/arm64 and Windows x64 (install.ps1)" ;;
esac
PLATFORM=${ASSET#rwh-}
command -v curl >/dev/null 2>&1 || err "curl is required"

# Every request goes through fetch: retries, HTTP errors as failures, no progress
# noise, and the token only when one was given (private repository).
fetch() {
    if [ -n "$TOKEN" ]; then curl -fsSL --retry 3 -H "Authorization: Bearer $TOKEN" "$@"
    else curl -fsSL --retry 3 "$@"; fi
}

if [ -z "$VERSION" ]; then
    if [ -n "$TOKEN" ]; then
        TAG=$(fetch "https://api.github.com/repos/$REPO/releases/latest" \
             | sed -n 's/.*"tag_name": *"\([^"]*\)".*/\1/p' | head -n 1) \
             || err "cannot query the latest release of $REPO"
    else
        URL=$(fetch -o /dev/null -w '%{url_effective}' "https://github.com/$REPO/releases/latest") \
             || err "cannot find the latest release of $REPO"
        case "$URL" in */releases/tag/*) TAG=${URL##*/tag/} ;; *) err "no stable release at https://github.com/$REPO/releases" ;; esac
    fi
    [ -n "$TAG" ] || err "no stable release at https://github.com/$REPO/releases"
else
    TAG=${VERSION#v}; TAG="v$TAG"
fi
if ! check_tag "$TAG"; then
    bad "'$TAG' is not a release version (expected vMAJOR.MINOR.PATCH or vMAJOR.MINOR.PATCH-PRERELEASE)"
fi
WANT=${TAG#v}

case "$INSTALL_DIR" in /*) ;; *) INSTALL_DIR="$PWD/$INSTALL_DIR" ;; esac
TARGET="$INSTALL_DIR/rwh"

printf 'Installing RimWorldHarness %s\n\n' "$TAG"
printf 'Platform      %s\n' "$PLATFORM"
printf 'Location      %s\n\n' "$TARGET"

# ---------------------------------------------------------------- download
# The temporary directory lives on the target filesystem so that the final move is
# one atomic rename; it is removed on every exit path, together with the target
# directory when this run created it and nothing was installed.
CREATED=false
if [ ! -d "$INSTALL_DIR" ]; then
    mkdir -p "$INSTALL_DIR" || err "cannot create $INSTALL_DIR (use --install-dir to choose another directory)"
    CREATED=true
fi
TMP=$(mktemp -d "$INSTALL_DIR/.rwh-install.XXXXXX") || err "cannot create a temporary directory in $INSTALL_DIR"
cleanup() {
    [ -n "${TMP:-}" ] && rm -rf "$TMP"
    $CREATED && rmdir "$INSTALL_DIR" 2>/dev/null
    return 0
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM

BASE="https://github.com/$REPO/releases/download/$TAG"
printf 'Downloading   '
fetch -o "$TMP/rwh" "$BASE/$ASSET" || { printf 'FAIL\n'; err "download failed: $BASE/$ASSET"; }
fetch -o "$TMP/checksums.txt" "$BASE/checksums.txt" || { printf 'FAIL\n'; err "download failed: $BASE/checksums.txt"; }
printf 'OK\n'

# ---------------------------------------------------------------- verify
printf 'Verifying     '
EXPECTED=$(awk -v n="$ASSET" '$2 == n { print $1; exit }' "$TMP/checksums.txt")
[ -n "$EXPECTED" ] || { printf 'FAIL\n'; err "checksums.txt has no entry for $ASSET"; }
if command -v sha256sum >/dev/null 2>&1; then
    sha() { sha256sum "$1" | awk '{print $1}'; }
elif command -v shasum >/dev/null 2>&1; then
    sha() { shasum -a 256 "$1" | awk '{print $1}'; }
else
    printf 'FAIL\n'; err "sha256sum or shasum is required to verify the download"
fi
ACTUAL=$(sha "$TMP/rwh")
[ "$ACTUAL" = "$EXPECTED" ] || { printf 'FAIL\n'; err "SHA-256 mismatch for $ASSET: expected $EXPECTED, got $ACTUAL. Nothing was installed."; }
printf 'OK\n'

# ---------------------------------------------------------------- install
printf 'Installing    '
chmod 755 "$TMP/rwh"
REPORTED=$("$TMP/rwh" --version 2>&1); RC=$?
if [ "$RC" -ne 0 ]; then
    printf 'FAIL\n'
    err "the downloaded rwh --version exited $RC${REPORTED:+: $REPORTED} (Linux builds need glibc; Alpine and other musl systems are not supported). The previous installation is unchanged."
fi
case "$REPORTED" in "$WANT" | "$WANT"+*) ;; *) printf 'FAIL\n'; err "the binary reports version $REPORTED, expected $WANT";; esac

if [ -f "$TARGET" ] && [ "$(sha "$TARGET")" = "$EXPECTED" ]; then
    CREATED=false
    printf 'OK\n\nRimWorldHarness %s is already installed.\n' "$TAG"
    exit 0
fi
mv -f "$TMP/rwh" "$TARGET" || { printf 'FAIL\n'; err "cannot replace $TARGET; the previous installation is unchanged"; }
CREATED=false
printf 'OK\n\nInstalled RimWorldHarness %s\n' "$TAG"

case ":$PATH:" in
    *":$INSTALL_DIR:"*) ;;
    *)  printf '\nnote: %s is not on PATH. Add it to your shell profile, for example:\n  export PATH="%s:$PATH"\n' "$INSTALL_DIR" "$INSTALL_DIR" ;;
esac
if [ "$OS" = Linux ] && ! command -v bwrap >/dev/null 2>&1; then
    printf '\nnote: rwh run needs bubblewrap (bwrap) with user namespaces; install it with your package manager.\n'
fi
exit 0
