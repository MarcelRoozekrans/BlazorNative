#!/usr/bin/env bash
# Phase 19.7: builds BnHost for a real iPhone, signed or unsigned, for either perf side.
#
# This script is the build step of the session kit, docs/ios-device-verification-handover.md. It runs on a
# Mac with Xcode, XcodeGen and the .NET SDK each side's global.json pins. CI runs it with
# --unsigned on macos-latest. It is written for the bash 3.2 that macOS ships.
#
# No signing material lives in the repo. The team id exists only on the command line, as --team.
#
# Every subcommand exits 0 on a pass. On a failure it exits 1 and prints one line on stderr that
# starts with "build.sh: ". The output of the tools it runs goes to stdout.
set -euo pipefail

readonly YOGA_VERSION=3.2.1
readonly RID=ios-arm64
readonly DEFAULT_BASELINE_REF=origin/perf/v0.15.0-marks
readonly HEAD_BUNDLE_ID=io.blazornative.bnhost
readonly V015_BUNDLE_ID=io.blazornative.bnhost.v015
readonly SAMPLE_PROJECT=samples/BlazorNative.SampleApp/BlazorNative.SampleApp.csproj
readonly DEVICE_ENTITLEMENTS=BnHost/BnHost.device.entitlements
# Written with an escaped dollar so it stays a literal string.
readonly UNEXPANDED_PREFIX="\$(AppIdentifierPrefix)"

usage() {
  cat <<'EOF'
usage: build.sh build --side head|v015 [--team <id>] [--unsigned] [--bundle-id <id>]
                      [--baseline-ref <ref>] [--device <id>] [--out <dir>]
       build.sh check-archive <path-to-.a-or-.o>
       build.sh check-entitlements [--group <name>] <printout-file>
       build.sh commit-label <tree>
       build.sh -h | --help

build
  Builds BnHost for a real iPhone: publishes the sample for ios-arm64, checks the archive is a
  device slice, builds libyoga.a for iphoneos, runs xcodegen and xcodebuild, and signs and
  installs the app when asked.

  --side head|v015      Which side to build. head builds this checkout. v015 builds a git
                        worktree of --baseline-ref, created under
                        ${TMPDIR:-/tmp}/bn-v015-<short sha> and reused when it is already there.
                        Each side builds with its own tree's global.json SDK.
  --team <id>           The Apple Developer team id that signs the app, for example ABCDE12345.
                        Required unless --unsigned is given. Never commit it.
  --unsigned            Build without signing, as CI does. Cannot be combined with --team or
                        --device.
  --bundle-id <id>      Overrides the bundle id, for when the default is registered to another
                        team. The defaults are io.blazornative.bnhost for head and
                        io.blazornative.bnhost.v015 for v015. A v015 id must end in .v015 and
                        a head id must not.
  --baseline-ref <ref>  The commit the v015 worktree is created from.
                        Default: origin/perf/v0.15.0-marks.
  --device <id>         Installs the signed app with xcrun devicectl on this device. List the
                        ids with: xcrun devicectl list devices
  --out <dir>           Where the build writes its files. Default: artifacts/ios-device in this
                        checkout, which git ignores.

  Files written to <out>:
    <side>-build.log           the publish, Yoga, xcodegen and xcodebuild output. It names the
                               signing identity, so do not publish it.
    dd-<side>/                 xcodebuild's derived data. The app is
                               dd-<side>/Build/Products/Debug-iphoneos/BnHost.app.
    entitlements-<side>.txt    the signed app's entitlements, signed builds only.
    <side>-meta.json           { "sdk", "commit" }: the tree's dotnet --version and its commit
                               label, see commit-label.
    yoga/                      the Yoga source tarball and per-side build files.

check-archive <path>
  Checks that a .a or .o is a device slice. xcrun lipo -archs must report arm64 alone, and
  xcrun vtool -show-build must report the LC_BUILD_VERSION platform IOS, read from the .o or
  from the first object in the .a. The platform check is what tells the slices apart: lipo
  prints arm64 for a simulator slice too. A simulator slice fails with IOSSIMULATOR in the
  message. BN_LIPO and BN_VTOOL override the two commands, for tests.

check-entitlements [--group <name>] <printout-file>
  Checks the output of codesign -d --entitlements :- for a signed app. Fails when it still
  holds the unexpanded $(AppIdentifierPrefix) variable, has no keychain-access-groups, or has
  no group that reads <10-character prefix>.<name>. Without --group, <name> may be either side's
  group, io.blazornative.bnhost or io.blazornative.bnhost.v015. build passes its side's group.
  The group does not follow --bundle-id: it comes from the side's device entitlements file.

commit-label <tree>
  Prints the commit label build writes into <side>-meta.json: the tree's 12-character short SHA,
  and when tracked files differ from HEAD, -dirty- and the first 8 hex digits of the git tree id
  of the tracked files as they are on disk, as in 0123456789ab-dirty-89abcdef. Tracked means in
  HEAD or added to the index with git add. The id hashes the files' content, so git's diff
  settings do not change it. Two builds of the same content get the same label, and other content
  another one, so interleave.ps1 -Resume refuses a side rebuilt from other uncommitted changes.
  Untracked files are not part of the label, even when the build reads them: git add a new source
  file before building. They are left out because the baseline worktree does not ignore every
  file build writes there, so counting them would change the label of an unchanged tree after its
  first build. The real git index is only read, never written.

Examples:
  scripts/ios-device/build.sh build --side head --team ABCDE12345 --device <device-id>
  scripts/ios-device/build.sh build --side v015 --team ABCDE12345 --device <device-id>
  scripts/ios-device/build.sh build --side head --unsigned
EOF
}

die() {
  printf 'build.sh: %s\n' "$*" >&2
  exit 1
}

log() {
  printf '==> %s\n' "$*"
}

# The commit label of a tree, see commit-label in the usage. It hashes content, not a patch: the tracked
# files are staged into a copy of the tree's index, and that copy's tree id is the hash, so no diff setting
# can change it. The copy starts from the real index, so a new file that was git added counts; when the copy
# cannot be read, it starts from HEAD instead. GIT_INDEX_FILE points the git calls below at the copy, so the
# real index is only copied, never written. A subshell, so its EXIT trap removes the copy on every exit.
commit_label() (
  tree=$1
  sha=$(git -C "$tree" rev-parse --short=12 HEAD) || die "git rev-parse failed in $tree"
  head_tree=$(git -C "$tree" rev-parse 'HEAD^{tree}') || die "git rev-parse failed in $tree"
  tmp=$(mktemp -d "${TMPDIR:-/tmp}/bn-commit-label.XXXXXX") || die "mktemp failed"
  trap 'rm -rf "$tmp"' EXIT
  real=$(git -C "$tree" rev-parse --path-format=absolute --git-path index) || die "git rev-parse failed in $tree"
  export GIT_INDEX_FILE="$tmp/index"
  if ! { [ -f "$real" ] && cp "$real" "$GIT_INDEX_FILE" && git -C "$tree" ls-files >/dev/null 2>&1; }; then
    rm -f "$GIT_INDEX_FILE"
    git -C "$tree" read-tree HEAD || die "git read-tree failed in $tree"
  fi
  git -C "$tree" add -u || die "could not stage the tracked files of $tree in a temporary index"
  work=$(git -C "$tree" write-tree) || die "git write-tree failed in $tree"
  if [ "$work" = "$head_tree" ]; then
    printf '%s\n' "$sha"
  else
    printf '%s-dirty-%s\n' "$sha" "${work:0:8}"
  fi
)

# Turns a file path into an absolute one. The file must exist.
abs_file() {
  local dir
  dir=$(cd "$(dirname "$1")" && pwd) || return 1
  printf '%s/%s\n' "$dir" "$(basename "$1")"
}

# Test-SideId from scripts/perf/perf-common.ps1, ported: the side and the bundle id must agree, so
# a baseline run can never measure HEAD's app. v015 needs an id ending in .v015, head one that does
# not. Prints the error and returns 1, or prints nothing and returns 0.
side_id_error() {
  local side=$1 id=$2
  if [ -z "${id//[[:space:]]/}" ]; then
    printf '%s\n' "--bundle-id must not be empty"
    return 1
  fi
  local suffixed=0
  case "$id" in *.v015) suffixed=1 ;; esac
  if [ "$side" = v015 ] && [ "$suffixed" -eq 0 ]; then
    printf '%s\n' "--side v015 needs the backport's bundle id ending in .v015, got '$id'"
    return 1
  fi
  if [ "$side" = head ] && [ "$suffixed" -eq 1 ]; then
    printf '%s\n' "--side head needs HEAD's bundle id, not the backport's '$id'"
    return 1
  fi
  return 0
}

# Prints the <string> values of the keychain-access-groups array in a plist printout, one per line.
keychain_groups() {
  tr '\n' ' ' <"$1" | awk '{
    i = index($0, "<key>keychain-access-groups</key>")
    if (i == 0) exit
    # The array ends at its </array> or, for an empty <array/>, at the next <key>.
    rest = substr($0, i + length("<key>keychain-access-groups</key>"))
    k = index(rest, "<key>")
    if (k > 0) rest = substr(rest, 1, k - 1)
    j = index(rest, "</array>")
    if (j > 0) rest = substr(rest, 1, j)
    while ((s = index(rest, "<string>")) > 0) {
      rest = substr(rest, s + 8)
      e = index(rest, "</string>")
      if (e == 0) break
      v = substr(rest, 1, e - 1)
      gsub(/^[ \t]+|[ \t]+$/, "", v)
      print v
      rest = substr(rest, e + 9)
    }
  }'
}

# Checks a codesign entitlements printout. $2 is the expected group after the prefix; when it is
# empty, either side's group is accepted.
check_entitlements() {
  local file=$1 want=${2-} groups g prefix rest wanted
  [ -f "$file" ] || die "no entitlements printout at $file"
  if grep -qF "$UNEXPANDED_PREFIX" "$file"; then
    die "$file still holds $UNEXPANDED_PREFIX: the keychain group did not expand at signing, which is a project or profile problem; never type a team id in its place"
  fi
  if ! grep -qF 'keychain-access-groups' "$file"; then
    die "$file has no keychain-access-groups key"
  fi
  wanted=${want:-$HEAD_BUNDLE_ID or $V015_BUNDLE_ID}
  groups=$(keychain_groups "$file")
  while IFS= read -r g; do
    [ -n "$g" ] || continue
    case "$g" in *.*) ;; *) continue ;; esac
    prefix=${g%%.*}
    rest=${g#*.}
    [[ $prefix =~ ^[A-Z0-9]{10}$ ]] || continue
    if [ -n "$want" ]; then
      [ "$rest" = "$want" ] || continue
    else
      [ "$rest" = "$HEAD_BUNDLE_ID" ] || [ "$rest" = "$V015_BUNDLE_ID" ] || continue
    fi
    log "entitlements: $file holds the keychain group $g"
    return 0
  done <<<"$groups"
  die "$file has no keychain-access-groups entry of the form <10-character prefix>.$wanted; found: $(printf '%s' "$groups" | tr '\n' ' ')"
}

# Sets the app target's bundle id and, when $4 is not empty, its entitlements file in a generated
# project.pbxproj. Doing it here, and not on the xcodebuild command line, keeps both settings off the
# SwiftPM targets, whose resource bundles would otherwise take the app's bundle id. Each setting must
# replace exactly 2 lines, the app target's Debug and Release configurations; the test target's
# .tests id does not match.
patch_pbxproj() {
  local pbx=$1 from_id=$2 to_id=$3 entitlements=${4-} tmp counts ids ents
  [ -f "$pbx" ] || die "no generated project at $pbx"
  tmp="$pbx.bn-tmp"
  counts=$(awk -v from_id="$from_id" -v to_id="$to_id" -v ent="$entitlements" '
    {
      line = $0
      t = line
      sub(/^[ \t]+/, "", t)
      indent = substr(line, 1, length(line) - length(t))
      if (t == "PRODUCT_BUNDLE_IDENTIFIER = " from_id ";" || t == "PRODUCT_BUNDLE_IDENTIFIER = \"" from_id "\";") {
        line = indent "PRODUCT_BUNDLE_IDENTIFIER = \"" to_id "\";"
        ids++
      } else if (ent != "" && (t == "CODE_SIGN_ENTITLEMENTS = BnHost/BnHost.entitlements;" || t == "CODE_SIGN_ENTITLEMENTS = \"BnHost/BnHost.entitlements\";")) {
        line = indent "CODE_SIGN_ENTITLEMENTS = \"" ent "\";"
        ents++
      }
      print line > out
    }
    END { printf "%d %d\n", ids, ents }
  ' out="$tmp" "$pbx") || die "could not rewrite $pbx"
  ids=${counts% *}
  ents=${counts#* }
  if [ "$ids" -ne 2 ]; then
    rm -f "$tmp"
    die "expected 2 app-target PRODUCT_BUNDLE_IDENTIFIER = $from_id lines in $pbx, found $ids"
  fi
  if [ -n "$entitlements" ] && [ "$ents" -ne 2 ]; then
    rm -f "$tmp"
    die "expected 2 app-target CODE_SIGN_ENTITLEMENTS = BnHost/BnHost.entitlements lines in $pbx, found $ents"
  fi
  mv "$tmp" "$pbx"
  log "project: app target bundle id $to_id${entitlements:+, entitlements $entitlements}"
}

check_archive_tmp=""
cleanup_check_archive() {
  if [ -n "$check_archive_tmp" ]; then rm -rf "$check_archive_tmp"; fi
}

check_archive() {
  local path=$1 abs obj listing member out platform archs
  local -a vtool lipo
  [ -f "$path" ] || die "no archive or object at $path"
  abs=$(abs_file "$path") || die "cannot resolve $path"
  case "$abs" in
    *.a)
      listing=$(ar -t "$abs" 2>&1) || die "ar -t could not list $abs"
      member=$(printf '%s\n' "$listing" | awk '/\.o$/ && !found { print; found = 1 }')
      [ -n "$member" ] || die "$abs holds no .o member"
      check_archive_tmp=$(mktemp -d "${TMPDIR:-/tmp}/bn-check-archive.XXXXXX") || die "mktemp failed"
      trap cleanup_check_archive EXIT
      (cd "$check_archive_tmp" && ar -x "$abs" "$member") || die "ar -x could not extract $member from $abs"
      obj="$check_archive_tmp/$member"
      ;;
    *.o) obj=$abs ;;
    *) die "check-archive takes a .a or a .o, got $path" ;;
  esac
  read -r -a lipo <<<"${BN_LIPO:-xcrun lipo}"
  archs=$("${lipo[@]}" -archs "$abs" 2>&1) || die "lipo -archs could not read $abs"
  archs=$(printf '%s' "$archs" | tr -s '[:space:]' ' ' | sed 's/^ //; s/ $//')
  [ "$archs" = arm64 ] || die "$path has architectures '$archs', not arm64 alone"
  log "archive: $path is arm64"
  read -r -a vtool <<<"${BN_VTOOL:-xcrun vtool}"
  out=$("${vtool[@]}" -show-build "$obj" 2>&1) || die "vtool -show-build could not read $obj"
  printf '%s\n' "$out"
  # vtool prints the platform by name on current Xcode and by number on older ones: IOS is 2 and
  # IOSSIMULATOR is 7. Both spellings are accepted, as in ios.yml's slice gate.
  platform=$(printf '%s\n' "$out" | awk '$1 == "platform" { print $2; exit }')
  case "$platform" in
    IOS | 2) log "archive: $path is an IOS device slice" ;;
    IOSSIMULATOR | 7) die "$path is an IOSSIMULATOR slice, not a device slice: LC_BUILD_VERSION platform $platform" ;;
    "") die "no LC_BUILD_VERSION platform in $path" ;;
    *) die "$path has LC_BUILD_VERSION platform '$platform', not IOS" ;;
  esac
}

# Reads deploymentTarget.iOS from an XcodeGen spec.
deployment_target() {
  awk '
    /^[[:space:]]*deploymentTarget:[[:space:]]*$/ { inside = 1; next }
    inside && $1 == "iOS:" { v = $2; gsub(/"/, "", v); print v; exit }
  ' "$1"
}

# Runs a command with its output on stdout and appended to the build log.
run_logged() {
  "$@" 2>&1 | tee -a "$build_log"
}

build() {
  local side="" team="" unsigned=0 bundle_id="" baseline_ref=$DEFAULT_BASELINE_REF device="" out=""
  while [ $# -gt 0 ]; do
    case "$1" in
      --side | --team | --bundle-id | --baseline-ref | --device | --out)
        [ $# -ge 2 ] && [ -n "$2" ] || die "$1 needs a value"
        case "$1" in
          --side) side=$2 ;;
          --team) team=$2 ;;
          --bundle-id) bundle_id=$2 ;;
          --baseline-ref) baseline_ref=$2 ;;
          --device) device=$2 ;;
          --out) out=$2 ;;
        esac
        shift 2
        ;;
      --unsigned) unsigned=1; shift ;;
      -h | --help) usage; exit 0 ;;
      *) die "unknown build argument '$1'; see build.sh -h" ;;
    esac
  done

  case "$side" in
    head | v015) ;;
    "") die "build needs --side head or --side v015" ;;
    *) die "--side must be head or v015, got '$side'" ;;
  esac
  if [ "$unsigned" -eq 1 ]; then
    [ -z "$team" ] || die "--team and --unsigned exclude each other"
    [ -z "$device" ] || die "--device needs a signed build; an unsigned app cannot be installed"
  else
    [ -n "$team" ] || die "a signed build needs --team <id>; pass --unsigned for an unsigned build"
    [[ $team =~ ^[A-Z0-9]{10}$ ]] || die "--team must be a 10-character Apple team id such as ABCDE12345, got '$team'"
  fi
  local default_id=$HEAD_BUNDLE_ID
  [ "$side" = head ] || default_id=$V015_BUNDLE_ID
  local id=${bundle_id:-$default_id} id_error
  if ! id_error=$(side_id_error "$side" "$id"); then die "$id_error"; fi

  local tool
  for tool in git dotnet xcrun xcodegen xcodebuild codesign curl tar ar awk; do
    command -v "$tool" >/dev/null 2>&1 || die "$tool is not on PATH; see build.sh -h"
  done
  [ -x /usr/libexec/PlistBuddy ] || die "/usr/libexec/PlistBuddy is missing; build.sh runs on macOS only"

  local script_dir repo
  script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
  repo=$(git -C "$script_dir" rev-parse --show-toplevel) || die "$script_dir is not inside a git checkout"
  [ -n "$out" ] || out="$repo/artifacts/ios-device"
  mkdir -p "$out" || die "cannot create $out"
  out=$(cd "$out" && pwd)
  build_log="$out/$side-build.log"
  : >"$build_log"

  # 1. The tree.
  local tree
  if [ "$side" = head ]; then
    tree=$repo
  else
    local sha short tmp wt got
    sha=$(git -C "$repo" rev-parse --verify --quiet "${baseline_ref}^{commit}") \
      || die "cannot resolve --baseline-ref '$baseline_ref'; fetch it first, for example: git fetch origin perf/v0.15.0-marks"
    short=$(git -C "$repo" rev-parse --short=12 "$sha")
    tmp=${TMPDIR:-/tmp}
    wt="${tmp%/}/bn-v015-$short"
    if [ -d "$wt" ]; then
      got=$(git -C "$wt" rev-parse HEAD 2>/dev/null) || die "$wt exists but is not a git worktree; remove it and rerun"
      [ "$got" = "$sha" ] || die "$wt is at $got, not $sha from $baseline_ref; remove it with git worktree remove and rerun"
      log "reusing the v015 worktree $wt at $short"
    else
      git -C "$repo" worktree prune
      run_logged git -C "$repo" worktree add --detach "$wt" "$sha" || die "git worktree add $wt failed"
      log "created the v015 worktree $wt at $short"
    fi
    tree=$wt
  fi
  local apple="$tree/src/BlazorNative.Apple"
  [ -f "$tree/global.json" ] || die "$tree has no global.json"
  [ -f "$apple/project.yml" ] || die "$apple has no project.yml"
  if [ "$unsigned" -eq 0 ] && [ ! -f "$apple/$DEVICE_ENTITLEMENTS" ]; then
    die "the $side tree has no src/BlazorNative.Apple/$DEVICE_ENTITLEMENTS; a signed build needs it"
  fi
  local min
  min=$(deployment_target "$apple/project.yml")
  [[ $min =~ ^[0-9]+(\.[0-9]+)*$ ]] || die "could not read deploymentTarget.iOS from $apple/project.yml"
  local sdk commit
  sdk=$(cd "$tree" && dotnet --version 2>/dev/null) || die "dotnet --version failed in $tree; install the SDK its global.json pins"
  [[ $sdk =~ ^[0-9][0-9A-Za-z.+-]*$ ]] || die "dotnet --version in $tree printed '$sdk', not a version"
  commit=$(commit_label "$tree") || die "could not read the commit label of $tree"
  if [[ $commit == *-dirty-* ]]; then
    log "warning: $tree has uncommitted changes; $side-meta.json names $commit, a label for this HEAD and these changes"
  fi
  log "side $side: tree $tree, commit $commit, SDK $sdk, iOS $min, bundle id $id"

  # 2. Publish the NativeAOT static archive and stage it with the runtime support libraries.
  log "publishing the sample for $RID"
  (cd "$tree" && run_logged dotnet publish "$SAMPLE_PROJECT" -c Release -r "$RID" -tl:off -nologo) \
    || die "dotnet publish for $RID failed; see $build_log"
  local tfm rfv
  tfm=$(cd "$tree" && dotnet msbuild "$SAMPLE_PROJECT" -nologo -getProperty:TargetFramework -p:RuntimeIdentifier="$RID" | tr -d '[:space:]') \
    || die "could not read the sample's TargetFramework"
  rfv=$(cd "$tree" && dotnet msbuild "$SAMPLE_PROJECT" -nologo -getProperty:RuntimeFrameworkVersion -p:RuntimeIdentifier="$RID" | tr -d '[:space:]') \
    || die "could not read the sample's RuntimeFrameworkVersion"
  [ -n "$tfm" ] || die "the sample has no TargetFramework for $RID"
  [ -n "$rfv" ] || die "the sample pins no RuntimeFrameworkVersion for $RID"
  local bin="$tree/samples/BlazorNative.SampleApp/bin/Release/$tfm/$RID" archive
  archive="$bin/publish/BlazorNative.Runtime.a"
  [ -f "$archive" ] || archive="$bin/native/BlazorNative.Runtime.a"
  [ -f "$archive" ] || die "no BlazorNative.Runtime.a under $bin/publish or $bin/native"

  # 3. The archive must be a device slice before anything links it.
  check_archive "$archive"

  local vendor="$apple/vendor"
  mkdir -p "$vendor"
  cp "$archive" "$vendor/libBlazorNative.Runtime.a"
  local pack_native="${NUGET_PACKAGES:-$HOME/.nuget/packages}/microsoft.netcore.app.runtime.nativeaot.$RID/$rfv/runtimes/$RID/native"
  [ -d "$pack_native" ] || die "the NativeAOT $RID runtime pack $rfv is not restored at $pack_native"
  [ -f "$pack_native/libbootstrapperdll.o" ] || die "libbootstrapperdll.o is missing under $pack_native"
  cp "$pack_native/libbootstrapperdll.o" "$vendor/bootstrapperdll.o"
  local -a support=()
  local f
  for f in "$pack_native"/*.a; do
    [ -f "$f" ] || continue
    case "$(basename "$f")" in
      libRuntime.ServerGC.a | libeventpipe-enabled.a | libstandalonegc-enabled.a) continue ;;
    esac
    support+=("$f")
  done
  [ "${#support[@]}" -gt 0 ] || die "no support .a under $pack_native"
  run_logged xcrun libtool -static -o "$vendor/libBnRuntimeSupport.a" "${support[@]}" \
    || die "libtool could not merge the runtime support libraries"

  # 4. libyoga.a for the device SDK.
  log "building libyoga.a $YOGA_VERSION for iphoneos, iOS $min"
  local yoga="$out/yoga" tarball yroot objdir ios_sdk cpp obj count=0
  tarball="$yoga/yoga-$YOGA_VERSION.tar.gz"
  mkdir -p "$yoga"
  if [ ! -f "$tarball" ]; then
    curl -fsSL "https://github.com/facebook/yoga/archive/refs/tags/v${YOGA_VERSION}.tar.gz" -o "$tarball.part" \
      || die "could not download Yoga $YOGA_VERSION"
    mv "$tarball.part" "$tarball"
  fi
  rm -rf "$yoga/src-$side" "$yoga/obj-$side"
  mkdir -p "$yoga/src-$side" "$yoga/obj-$side"
  tar xzf "$tarball" -C "$yoga/src-$side" || die "could not unpack $tarball"
  yroot="$yoga/src-$side/yoga-$YOGA_VERSION"
  objdir="$yoga/obj-$side"
  [ -f "$yroot/yoga/Yoga.h" ] || die "Yoga.h not found under $yroot/yoga"
  ios_sdk=$(xcrun --sdk iphoneos --show-sdk-path) || die "the iphoneos SDK is not installed"
  while IFS= read -r cpp; do
    obj="$objdir/$(printf '%s' "${cpp#"$yroot"/}" | tr '/.' '__').o"
    run_logged xcrun -sdk iphoneos clang++ -arch arm64 -isysroot "$ios_sdk" \
      "-miphoneos-version-min=$min" -std=c++20 -O2 -fPIC \
      -I"$yroot" -c "$cpp" -o "$obj" || die "clang++ failed on $cpp; see $build_log"
    count=$((count + 1))
  done < <(find "$yroot/yoga" -name '*.cpp' | sort)
  [ "$count" -gt 0 ] || die "no Yoga .cpp found under $yroot/yoga"
  log "compiled $count Yoga translation units"
  run_logged xcrun libtool -static -o "$vendor/libyoga.a" "$objdir"/*.o || die "libtool could not build libyoga.a"
  rm -rf "$vendor/yoga-include"
  mkdir -p "$vendor/yoga-include"
  cp -R "$yroot/yoga" "$vendor/yoga-include/yoga"
  rm -f "$vendor/yoga-include/yoga/module.modulemap"

  # 5. The Xcode project.
  log "generating BnHost.xcodeproj"
  (cd "$apple" && run_logged xcodegen generate --spec project.yml) || die "xcodegen generate failed; see $build_log"
  local device_ent=""
  [ "$unsigned" -eq 1 ] || device_ent=$DEVICE_ENTITLEMENTS
  patch_pbxproj "$apple/BnHost.xcodeproj/project.pbxproj" "$default_id" "$id" "$device_ent"
  local -a pinned=()
  if [ -f "$apple/Package.resolved" ]; then
    local dest="$apple/BnHost.xcodeproj/project.xcworkspace/xcshareddata/swiftpm"
    mkdir -p "$dest"
    cp "$apple/Package.resolved" "$dest/Package.resolved"
    pinned=(-onlyUsePackageVersionsFromResolvedFile)
  fi

  # 6. xcodebuild.
  local dd="$out/dd-$side"
  local -a xb=(build -project BnHost.xcodeproj -scheme BnHost -sdk iphoneos
    -destination generic/platform=iOS -configuration Debug -derivedDataPath "$dd")
  if [ "${#pinned[@]}" -gt 0 ]; then xb+=("${pinned[@]}"); fi
  if [ "$unsigned" -eq 1 ]; then
    xb+=(CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY=)
  else
    xb+=(-allowProvisioningUpdates CODE_SIGNING_ALLOWED=YES CODE_SIGNING_REQUIRED=YES
      CODE_SIGN_STYLE=Automatic "DEVELOPMENT_TEAM=$team")
  fi
  log "xcodebuild ${xb[*]}"
  (cd "$apple" && run_logged xcodebuild "${xb[@]}") || die "xcodebuild failed; see $build_log"
  local app="$dd/Build/Products/Debug-iphoneos/BnHost.app"
  [ -d "$app" ] || die "xcodebuild left no app at $app"
  local got_id
  got_id=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$app/Info.plist") \
    || die "could not read CFBundleIdentifier from $app/Info.plist"
  [ "$got_id" = "$id" ] || die "side $side must build bundle id $id, but the app is $got_id"
  log "built $app as $got_id"

  # 7. The signed app's entitlements.
  if [ "$unsigned" -eq 0 ]; then
    local printout="$out/entitlements-$side.txt"
    codesign -d --entitlements :- "$app" >"$printout" 2>>"$build_log" \
      || die "codesign could not print the entitlements of $app"
    cat "$printout"
    printf '\n'
    # The side's keychain group is its default bundle id, the name its device entitlements file
    # declares. It stays the same when --bundle-id overrides the app's id.
    check_entitlements "$printout" "$default_id"
  fi

  # 8. Install. devicectl's output names the device, so it stays out of the log.
  if [ -n "$device" ]; then
    log "installing on the device"
    xcrun devicectl device install app --device "$device" "$app" || die "xcrun devicectl could not install $app"
  fi

  # 9. The side's meta.
  printf '{ "sdk": "%s", "commit": "%s" }\n' "$sdk" "$commit" >"$out/$side-meta.json"
  log "wrote $out/$side-meta.json"
  log "done: side $side"
}

build_log=/dev/null

main() {
  [ $# -gt 0 ] || die "missing subcommand; see build.sh -h"
  local cmd=$1
  shift
  case "$cmd" in
    -h | --help) usage ;;
    build) build "$@" ;;
    check-archive)
      [ $# -eq 1 ] || die "check-archive takes one path"
      check_archive "$1"
      ;;
    check-entitlements)
      if [ "${1-}" = --group ]; then
        [ $# -eq 3 ] && [ -n "$2" ] || die "check-entitlements --group takes a name and one path"
        check_entitlements "$3" "$2"
      else
        [ $# -eq 1 ] || die "check-entitlements takes [--group <name>] and one path"
        check_entitlements "$1"
      fi
      ;;
    commit-label)
      [ $# -eq 1 ] || die "commit-label takes one tree"
      commit_label "$1"
      ;;
    *) die "unknown subcommand '$cmd'; see build.sh -h" ;;
  esac
}

main "$@"
