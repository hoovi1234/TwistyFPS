#!/bin/sh
# Builds TwistyUpscaler.dll (Windows x64) with clang + lld, no SDK or C runtime needed.
# Output: ../Build/TwistyUpscaler.dll
set -eu
here=$(cd "$(dirname "$0")" && pwd)
out="$here/../Build"
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$out"

cat > "$tmp/kernel32.def" <<'DEF'
LIBRARY kernel32.dll
EXPORTS
GetModuleHandleA
LoadLibraryA
GetProcAddress
VirtualProtect
DEF
llvm-dlltool -m i386:x86-64 -d "$tmp/kernel32.def" -l "$tmp/kernel32.lib"

# Optional: build.sh <output path> <extra clang flags...> (the test uses this for a variant).
dll=${1:-"$out/TwistyUpscaler.dll"}
[ $# -gt 0 ] && shift
clang --target=x86_64-pc-windows-msvc -O2 -Wall -Wextra -Werror -ffreestanding -fno-stack-protector \
    -mno-stack-arg-probe -fno-builtin "$@" -c "$here/upscaler.c" -o "$tmp/upscaler.obj"
lld-link /dll /noentry /nodefaultlib /noimplib /Brepro /machine:x64 /out:"$dll" "$tmp/upscaler.obj" "$tmp/kernel32.lib"
echo "TwistyUpscaler.dll -> $dll"
