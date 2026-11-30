#!/usr/bin/env bash
# Installs Z3 to ~/.verifiable/z3 (or the directory given as the first argument).
# The version is pinned to the one the Verifiable.Z3 package ships and `verifiable-query tools install` downloads
# (src/Verifiable.Query/NativeTools.cs), and the download is checked against its SHA-256 there. A new Z3 release can
# change which proofs succeed, so it is adopted on purpose, by changing the version and hashes in both places.
set -euo pipefail

DEST="${1:-$HOME/.verifiable/z3}"
Z3_VERSION_NUMBER="5.3.3"
VERSION="z3-${Z3_VERSION_NUMBER}"

if [ -x "$DEST/z3" ]; then
  VER="$("$DEST/z3" --version)"
  if [[ "$VER" == "Z3 version ${Z3_VERSION_NUMBER} "* ]]; then
    echo "Z3 already installed at $DEST/z3 ($VER)"
    echo "VERIFIABLE_Z3_PATH=$DEST/z3"
    exit 0
  fi
  echo "Replacing $VER at $DEST/z3 with Z3 ${Z3_VERSION_NUMBER}."
fi

OS="$(uname -s)"
ARCH="$(uname -m)"

case "${OS}:${ARCH}" in
  Linux:x86_64)
    ASSET="${VERSION}-x64-glibc-2.39.zip"
    SHA256="d56f60b06f432f33de5810f7f1a384a339131f361e2d54d08ea83eea14326880"
    ;;
  Linux:aarch64|Linux:arm64)
    ASSET="${VERSION}-arm64-glibc-2.38.zip"
    SHA256="d4586e12af2609499e07d615ac578256125b19f396f0d6ca358fe7b22988bcec"
    ;;
  Darwin:arm64)
    ASSET="${VERSION}-arm64-osx-13.3.zip"
    SHA256="6957e6c75266d7ca8fa77030e86e83d78624567dcdf34cc11f4192fdc6f93c6b"
    ;;
  Darwin:x86_64)
    ASSET="${VERSION}-x64-osx-13.3.zip"
    SHA256="ace69787d5a21762154b103abe68178188f38e02362fb0f82d346621af90f8e7"
    ;;
  *)
    echo "Unsupported platform ${OS}:${ARCH}. Please install Z3 ${Z3_VERSION_NUMBER} manually and set VERIFIABLE_Z3_PATH." >&2
    exit 1
    ;;
esac

ASSET_URL="https://github.com/Z3Prover/z3/releases/download/${VERSION}/${ASSET}"

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

echo "Downloading Z3 from $ASSET_URL ..."
curl -fsSL "$ASSET_URL" -o "$TMP_DIR/z3.zip"

if command -v sha256sum >/dev/null 2>&1; then
  ACTUAL="$(sha256sum "$TMP_DIR/z3.zip" | cut -d' ' -f1)"
else
  ACTUAL="$(shasum -a 256 "$TMP_DIR/z3.zip" | cut -d' ' -f1)"
fi
if [ "$ACTUAL" != "$SHA256" ]; then
  echo "Checksum mismatch for $ASSET: expected $SHA256, got $ACTUAL. Nothing was installed." >&2
  exit 1
fi

if command -v unzip >/dev/null 2>&1; then
  unzip -q "$TMP_DIR/z3.zip" -d "$TMP_DIR/extract"
else
  python3 -m zipfile -e "$TMP_DIR/z3.zip" "$TMP_DIR/extract"
fi

BIN_DIR="$(dirname "$(find "$TMP_DIR/extract" -type f -name z3 | head -n 1)")"
if [ -z "$BIN_DIR" ] || [ ! -d "$BIN_DIR" ]; then
  echo "Failed to locate z3 binary in archive." >&2
  exit 1
fi

mkdir -p "$DEST"
cp -R "$BIN_DIR"/* "$DEST/"
chmod +x "$DEST/z3"

VER="$("$DEST/z3" --version)"
echo "Successfully installed $VER to $DEST/z3"
echo "VERIFIABLE_Z3_PATH=$DEST/z3"
