[CmdletBinding()]
param(
    # Runtime identifier to build for. android-arm64 is for devices, android-x64 for the emulator, and win-x64 builds
    # the libraries that can be validated on desktop (Jolt shim, shader translator).
    [ValidateSet('android-arm64','android-x64','win-x64')]
    [string]$RuntimeIdentifier='android-arm64',
    # Build only these libraries (names as in the list at the end of this script); all by default.
    [string[]]$Library,
    # Android NDK root; defaults to ANDROID_NDK_HOME, then the NDK the editor's Android build support installs.
    [string]$NdkRoot,
    # Android SDK root; its cmake package is used when CMake is not on PATH.
    [string]$SdkRoot
)
# Builds the native libraries the engine needs on platforms the BRUTAL packages do not ship, into
# .build/natives/<rid>/: the Jolt shim (Native/JoltShim) and the shader translator (Native/ShaderTranslator) everywhere;
# for Android also the platform backend (Native/AndroidPlatform), Box2D, meshoptimizer, OpenAL Soft and the imgui, stb,
# gli and Ktx libraries (Native/BrutalShims, Native/KtxShim). Third-party sources are cloned into .build/external at
# pinned commits.
$ErrorActionPreference='Stop'
# powershell -File passes "-Library a,b" as one string.
$Library=@($Library | ForEach-Object {$_ -split ','} | Where-Object {$_})
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$external=Join-Path $root '.build/external'
$output=Join-Path $root ".build/natives/$RuntimeIdentifier"
$native=Join-Path $root 'Engine/BrutalForge.Runtime/Native'
New-Item -ItemType Directory -Force -Path $external,$output | Out-Null

# A shallow checkout of $Commit; $Tag recreates the release tag for projects whose build reads their version from git.
function Get-Checkout([string]$Name,[string]$Url,[string]$Commit,[string]$Tag) {
    $dir=Join-Path $external $Name
    if(-not (Test-Path (Join-Path $dir '.git'))) {
        git init -q $dir
        git -C $dir remote add origin $Url
    }
    if((git -C $dir rev-parse --verify --quiet HEAD) -ne $Commit) {
        git -C $dir fetch -q --depth 1 origin $Commit
        if($LASTEXITCODE -ne 0) {throw "Cannot fetch $Name at $Commit."}
        git -C $dir checkout -q --detach $Commit
        if($LASTEXITCODE -ne 0) {throw "Cannot check out $Name at $Commit."}
    }
    if($Tag -and -not (git -C $dir tag -l $Tag)) {git -C $dir tag $Tag $Commit}
    $dir
}

$cmake=(Get-Command cmake.exe -ErrorAction SilentlyContinue).Source
if(-not $cmake) {
    if(-not $SdkRoot) {$SdkRoot=Join-Path $env:LOCALAPPDATA 'BrutalForge/BuildSupport/Android/sdk'}
    $cmake=Get-ChildItem (Join-Path $SdkRoot 'cmake') -Directory -ErrorAction SilentlyContinue | Sort-Object Name |
        ForEach-Object {Join-Path $_.FullName 'bin/cmake.exe'} | Where-Object {Test-Path $_} | Select-Object -Last 1
}
if(-not $cmake) {throw 'CMake is required to build native libraries. Install Android build support again (it adds CMake), or put CMake on PATH.'}
if(-not (Get-Command git.exe -ErrorAction SilentlyContinue)) {throw 'Git is required to fetch the native library sources. Install Git and put it on PATH.'}

if($RuntimeIdentifier -like 'android-*') {
    if(-not $NdkRoot) {$NdkRoot=$env:ANDROID_NDK_HOME}
    if(-not $NdkRoot) {$NdkRoot=Get-ChildItem (Join-Path $env:LOCALAPPDATA 'BrutalForge/BuildSupport/Android') -Directory -Filter 'android-ndk-*' -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1 -ExpandProperty FullName}
    if(-not $NdkRoot -or -not (Test-Path (Join-Path $NdkRoot 'build/cmake/android.toolchain.cmake'))) {throw 'Android NDK not found. Install Android build support in the editor, or pass -NdkRoot.'}
    $abi=@{'android-arm64'='arm64-v8a';'android-x64'='x86_64'}[$RuntimeIdentifier]
    $strip=Join-Path $NdkRoot 'toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-strip.exe'
}

# Configures, builds and copies one CMake project's shared libraries (stripped on Android) into $output. Libraries are
# found anywhere in the build tree, since third-party projects place them in their own subfolders.
function Build-Native([string]$Name,[string]$Source,[string[]]$Libraries,[string[]]$Arguments=@()) {
    if($Library -and $Library -notcontains $Name) {return}
    Write-Host "Building $Name for $RuntimeIdentifier"
    $build=Join-Path $root ".build/natives/build/$Name-$RuntimeIdentifier"
    if($RuntimeIdentifier -like 'android-*') {
        & $cmake -S $Source -B $build -G 'MinGW Makefiles' "-DCMAKE_MAKE_PROGRAM=$NdkRoot/prebuilt/windows-x86_64/bin/make.exe" `
            "-DCMAKE_TOOLCHAIN_FILE=$NdkRoot/build/cmake/android.toolchain.cmake" "-DANDROID_ABI=$abi" -DANDROID_PLATFORM=android-24 `
            -DCMAKE_BUILD_TYPE=Release -DCMAKE_POLICY_VERSION_MINIMUM=3.5 "-DCMAKE_SHARED_LINKER_FLAGS=-Wl,-z,max-page-size=16384" @Arguments
        if($LASTEXITCODE -ne 0) {throw "$Name configure failed."}
        & $cmake --build $build -j ([Environment]::ProcessorCount)
        if($LASTEXITCODE -ne 0) {throw "$Name build failed."}
        foreach($name in $Libraries) {
            $built=Get-ChildItem $build -Recurse -File -Filter "lib$name.so" | Select-Object -First 1
            if(-not $built) {throw "$Name built no lib$name.so."}
            & $strip --strip-unneeded -o (Join-Path $output "lib$name.so") $built.FullName
            if($LASTEXITCODE -ne 0) {throw "Stripping lib$name.so failed."}
            # The unstripped copy goes into the Play Console's native debug symbols file (Build-Android.ps1).
            $symbols=Join-Path $root ".build/natives/$RuntimeIdentifier-symbols"
            New-Item -ItemType Directory -Force -Path $symbols | Out-Null
            Copy-Item $built.FullName (Join-Path $symbols "lib$name.so") -Force
        }
    } else {
        & $cmake -S $Source -B $build -G 'Visual Studio 17 2022' -A x64 -DCMAKE_POLICY_VERSION_MINIMUM=3.5 @Arguments
        if($LASTEXITCODE -ne 0) {throw "$Name configure failed."}
        & $cmake --build $build --config Release -- /m
        if($LASTEXITCODE -ne 0) {throw "$Name build failed."}
        foreach($name in $Libraries) {
            $built=Get-ChildItem $build -Recurse -File -Filter "$name.dll" | Where-Object FullName -like '*Release*' | Select-Object -First 1
            if(-not $built) {throw "$Name built no $name.dll."}
            Copy-Item $built.FullName (Join-Path $output "$name.dll") -Force
        }
    }
}
$android=$RuntimeIdentifier -like 'android-*'

# Must match the commit Brutal.Jolt's bindings were generated from (their doc links name it).
if(-not $Library -or $Library -contains 'jolt') {
    $jolt=Get-Checkout 'JoltPhysics' 'https://github.com/jrouwe/JoltPhysics' 'e77f175595e64cb44218cc9d9d56fc365ad0e36a'
    Build-Native 'jolt' (Join-Path $native 'JoltShim') @('jolt') @("-DJOLT_SOURCE_DIR=$jolt")
}

# Desktop GLSL -> OpenGL ES GLSL (glslang + SPIRV-Cross, Vulkan SDK 1.4.363.0).
if(-not $Library -or $Library -contains 'shadertranslator') {
    $glslang=Get-Checkout 'glslang' 'https://github.com/KhronosGroup/glslang' 'e1b562a8bed273a02f30b59b66a5d499793cede5'
    $spirvCross=Get-Checkout 'SPIRV-Cross' 'https://github.com/KhronosGroup/SPIRV-Cross' 'f11ba9f0b21ba8fc15153d50a2a1ae31ab1cf8f7'
    Build-Native 'shadertranslator' (Join-Path $native 'ShaderTranslator') @('shadertranslator') @("-DGLSLANG_SOURCE_DIR=$glslang","-DSPIRV_CROSS_SOURCE_DIR=$spirvCross")
}

if($android -and (-not $Library -or $Library -contains 'android-platform')) {
    # GLFW 3.4 (tag 3.4) supplies only the public header the Android backend implements.
    $glfw=Get-Checkout 'glfw' 'https://github.com/glfw/glfw' '7b6aead9fb88b3623e3b3725ebb42670cbe4c579'
    Build-Native 'android-platform' (Join-Path $native 'AndroidPlatform') @('glfw','glad') @("-DGLFW_INCLUDE_DIR=$glfw/include")
}

# Libraries BRUTAL ships only for desktop platforms. Stock projects where the bindings use the library's own C API;
# shims (Native/BrutalShims, Native/KtxShim) where they bind to BRUTAL-specific entry points.
if($android) {
    if(-not $Library -or $Library -contains 'box2d') {
        # v3.1.1: b2GetVersion of BRUTAL's box2d reports 3.1.1, and b2DefaultWorldDef returns its b2WorldDef by value.
        $box2d=Get-Checkout 'box2d' 'https://github.com/erincatto/box2d' '8c661469c9507d3ad6fbd2fea3f1aa71669c2fe3'
        Build-Native 'box2d' $box2d @('box2d') @('-DBUILD_SHARED_LIBS=ON','-DBOX2D_SAMPLES=OFF','-DBOX2D_BENCHMARKS=OFF','-DBOX2D_DOCS=OFF','-DBOX2D_UNIT_TESTS=OFF','-DBOX2D_VALIDATE=OFF')
    }
    if(-not $Library -or $Library -contains 'meshoptimizer') {
        $meshoptimizer=Get-Checkout 'meshoptimizer' 'https://github.com/zeux/meshoptimizer' '9e1f07b159d3cb777f1c67ed31fc11fd117986f4'
        Build-Native 'meshoptimizer' $meshoptimizer @('meshoptimizer') @('-DMESHOPT_BUILD_SHARED_LIBS=ON')
    }
    if(-not $Library -or $Library -contains 'openal') {
        # OpenAL Soft 1.25.2, playing through OpenSL ES on Android.
        $openal=Get-Checkout 'openal-soft' 'https://github.com/kcat/openal-soft' 'b2c48f7718ef3fcf67921a8b6534c4914e328970'
        Build-Native 'openal' $openal @('openal') @('-DALSOFT_UTILS=OFF','-DALSOFT_EXAMPLES=OFF','-DALSOFT_TESTS=OFF','-DALSOFT_INSTALL=OFF',
            '-DALSOFT_INSTALL_CONFIG=OFF','-DALSOFT_INSTALL_HRTF_DATA=OFF','-DALSOFT_INSTALL_AMBDEC_PRESETS=OFF','-DALSOFT_REQUIRE_OPENSL=ON')
    }
    if(-not $Library -or $Library -contains 'shims') {
        # Dear ImGui at the tag Brutal.ImGui 2026.10.3 was generated from (its doc links name it).
        $imgui=Get-Checkout 'imgui-brutal' 'https://github.com/RocketWerkz/imgui' '6095baf16556b1028d64ea2961ee3ac472ee3a0a'
        $stb=Get-Checkout 'stb' 'https://github.com/nothings/stb' '6b5799bae8a1fe3792691ef4b72ae26434c3e799'
        $gli=Get-Checkout 'gli' 'https://github.com/g-truc/gli' '3542f8830178061e0661f5df1e89d36ba7d7b0ab'
        $glm=Get-Checkout 'glm' 'https://github.com/g-truc/glm' '0af55ccecd98d4e5a8d1fad7de25ba429d60e863'
        Build-Native 'shims' (Join-Path $native 'BrutalShims') @('imgui','stb','gli') @("-DIMGUI_SOURCE_DIR=$imgui","-DSTB_SOURCE_DIR=$stb","-DGLI_SOURCE_DIR=$gli","-DGLM_SOURCE_DIR=$glm")
    }
    if(-not $Library -or $Library -contains 'ktx') {
        # KTX-Software v4.4.2; its build reads the version from the release tag.
        $ktx=Get-Checkout 'KTX-Software' 'https://github.com/KhronosGroup/KTX-Software' '4d6fc70eaf62ad0558e63e8d97eb9766118327a6' 'v4.4.2'
        Build-Native 'ktx' (Join-Path $native 'KtxShim') @('Ktx') @("-DKTX_SOURCE_DIR=$ktx")
    }
}
Write-Host "Native libraries for $RuntimeIdentifier are in $output"
