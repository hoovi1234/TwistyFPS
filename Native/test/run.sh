#!/bin/sh
# Tests TwistyUpscaler.dll outside the game: a harness drives it on a real D3D11 device under Proton's Wine + DXVK,
# with a fake openvr_api.dll whose IVRCompositor_026::Submit records what it receives. Checks: the shader compiles
# with Proton's d3dcompiler_47, the hook installs, frames are upscaled 2x, Unity's compute bindings are restored,
# the result matches a gradient and recovers detail from jittered frames better than bilinear.
# Usage: Native/test/run.sh [path to Proton's "files" folder]
set -eu
here=$(cd "$(dirname "$0")" && pwd)
proton=${1:-"$HOME/.local/share/Steam/steamapps/common/Proton - Experimental/files"}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

"$here/../build.sh" >/dev/null
cp "$here/../../Build/TwistyUpscaler.dll" "$work/"
cp "$proton/lib/wine/dxvk/x86_64-windows/d3d11.dll" "$proton/lib/wine/dxvk/x86_64-windows/dxgi.dll" "$work/"
cp "$proton/lib/vkd3d/x86_64-windows/"*.dll "$work/"

cd "$work"
printf 'LIBRARY kernel32.dll\nEXPORTS\nLoadLibraryA\nGetProcAddress\nExitProcess\n' > k32.def
printf 'LIBRARY msvcrt.dll\nEXPORTS\nprintf\npowf\nsinf\n' > msvcrt.def
printf 'LIBRARY d3d11.dll\nEXPORTS\nD3D11CreateDevice\n' > d3d11.def
for l in k32 msvcrt d3d11; do llvm-dlltool -m i386:x86-64 -d $l.def -l $l.lib; done
cf="--target=x86_64-pc-windows-msvc -O1 -ffreestanding -fno-stack-protector -mno-stack-arg-probe -w"
clang $cf -c "$here/fakevr.c" -o fakevr.obj
lld-link /dll /noentry /nodefaultlib /noimplib /out:openvr_api.dll fakevr.obj
clang $cf -c "$here/harness.c" -o harness.obj
lld-link /subsystem:console /entry:mainCRTStartup /nodefaultlib /out:harness.exe harness.obj k32.lib msvcrt.lib d3d11.lib
# Variants where the reported motion or jitter direction is wrong: the helper must detect it from the frames.
for v in "my -DMSY=-1" "mxy -DMSX=-1 -DMSY=-1" "jy -DJSY=-1"; do
    set -- $v
    name=$1; shift
    clang $cf "$@" -c "$here/harness.c" -o "harness-$name.obj"
    lld-link /subsystem:console /entry:mainCRTStartup /nodefaultlib /out:"harness-$name.exe" "harness-$name.obj" k32.lib msvcrt.lib d3d11.lib
done

run() {
    WINEPREFIX="$work/pfx" WINEDEBUG=-all WINEDLLPATH="$proton/lib/wine" WINEDLLOVERRIDES="d3d11,dxgi=n;mscoree,mshtml=" \
        DXVK_LOG_LEVEL=none "$proton/bin/wine" "${1:-harness.exe}" 2>/dev/null | grep -vE '^$'
}
run

# Wrong directions reported: after the first moving frames the helper should pick the right ones (motion dir 1 = Y
# reversed, 3 = both reversed; jitter flipped 1), and error and shake should come back to the normal run's.
echo "--- motion vectors' Y reversed (expect motion dir 1 once things move)"
run harness-my.exe | grep -E '^motion' || true
echo "--- motion vectors reversed on both axes (expect motion dir 3 once things move)"
run harness-mxy.exe | grep -E '^motion' || true
echo "--- jitter Y reversed (expect jitter flipped 1)"
run harness-jy.exe | grep -E '^motion' || true

# Not enough video memory: a variant that needs 100 GB free must pass every frame through (reason 11), untouched.
echo "--- with an impossible memory margin (expect upscaled=0, reason=11, tex=ORIGINAL)"
"$here/../build.sh" "$work/TwistyUpscaler.dll" -DTU_MEMORY_MARGIN_MB=100000 >/dev/null
run | grep -E 'stats|video memory|last submit' || true

# Room for one eye's images but not both (the test's 640x576 output: one eye plus the runtime's swapchain is about
# 15 MB, both eyes about 22 MB): both eyes must be refused together. One eye upscaled and the other passed through
# shows the other eye's raw jitter; since 1.1.4 the eyes' images are only ever made as a pair.
echo "--- with room for one eye only (expect upscaled=0, reason=11)"
"$here/../build.sh" "$work/TwistyUpscaler.dll" -DTU_TEST_FREE_MB=1000 -DTU_MEMORY_MARGIN_MB=982 >/dev/null
run | grep -E 'stats|video memory' || true
