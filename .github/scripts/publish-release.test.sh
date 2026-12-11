#!/usr/bin/env bash
# Tests publish-release.sh on this computer. Nothing is sent to GitHub.
#
# Each case makes a scratch git repository holding the backend's project file, sets
# GITHUB_SHA and GITHUB_REPOSITORY, and puts a stand-in gh first on PATH. The
# stand-in answers `gh release list` from the case's releases, keeps a release that
# `gh release create` makes, and records every call. Needs git and jq.
#
#   bash .github/scripts/publish-release.test.sh
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
script=$here/publish-release.sh
real_project=$here/../../backend/AnimeTracker.Api/AnimeTracker.Api.csproj
project_path=backend/AnimeTracker.Api/AnimeTracker.Api.csproj

command -v jq > /dev/null || { echo "These tests need jq."; exit 1; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# Scratch commits get a test identity and ignore this computer's git settings.
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
export GIT_AUTHOR_NAME=Tester GIT_AUTHOR_EMAIL=tester@example.com
export GIT_COMMITTER_NAME=Tester GIT_COMMITTER_EMAIL=tester@example.com

mkdir -p "$work/bin"
cat > "$work/bin/gh" << 'STAND_IN'
#!/usr/bin/env bash
# Stand-in gh. Records each call in $FAKE_GH/calls, as one line with every argument
# in brackets, and answers from $FAKE_GH/releases.json: a list of
# {"tagName", "isLatest", "isDraft"}, newest first, as gh lists releases.
set -euo pipefail
call=""
for arg in "$@"; do call+="[$arg] "; done
echo "${call% }" >> "$FAKE_GH/calls"

if (( $# < 2 )) || [[ $1 != release ]]; then
  echo "stand-in gh: no answer for: $*" >&2
  exit 2
fi
subcommand=$2
shift 2
releases=$FAKE_GH/releases.json

case $subcommand in
  list)
    fields="" filter="." limit=30 exclude_drafts=false
    while (( $# )); do
      case $1 in
        --repo) shift 2 ;;
        --json) fields=$2; shift 2 ;;
        --jq) filter=$2; shift 2 ;;
        --limit) limit=$2; shift 2 ;;
        --exclude-drafts) exclude_drafts=true; shift ;;
        *) echo "unknown flag: $1" >&2; exit 1 ;;
      esac
    done
    # gh refuses a field that its releases don't have.
    IFS=, read -r -a names <<< "$fields"
    for name in "${names[@]}"; do
      case $name in
        createdAt | isDraft | isImmutable | isLatest | isPrerelease | name | publishedAt | tagName) ;;
        *) echo "Unknown JSON field: \"$name\"" >&2; exit 1 ;;
      esac
    done
    jq -r --arg fields "$fields" --argjson limit "$limit" --argjson exclude_drafts "$exclude_drafts" "
      map(select((\$exclude_drafts | not) or (.isDraft | not)))
      | .[:\$limit]
      | map(with_entries(select(.key as \$key | \$fields | split(\",\") | index(\$key))))
      | $filter" "$releases"
    ;;
  create)
    tag=$1
    shift
    repo="" read_notes=false
    while (( $# )); do
      case $1 in
        --repo) repo=$2; shift 2 ;;
        --title | --target) shift 2 ;;
        --notes-file) [[ $2 == - ]] && read_notes=true; shift 2 ;;
        --latest | --verify-tag) shift ;;
        *) echo "unknown flag: $1" >&2; exit 1 ;;
      esac
    done
    if [[ $read_notes == true ]]; then
      cat > "$FAKE_GH/notes"
    fi
    if [[ -e $FAKE_GH/create-fails ]]; then
      echo "HTTP 502: Server Error" >&2
      exit 1
    fi
    jq --arg tag "$tag" 'map(.isLatest = false) | [{tagName: $tag, isLatest: true, isDraft: false}] + .' \
      "$releases" > "$releases.next"
    mv "$releases.next" "$releases"
    echo "https://github.com/$repo/releases/tag/$tag"
    ;;
  *)
    echo "stand-in gh: no answer for: release $subcommand" >&2
    exit 2
    ;;
esac
STAND_IN
chmod +x "$work/bin/gh"

passed=0 failed=0 cases=0 status=0 tick=1700000000

# Starts a case: an empty scratch repository, and a stand-in with no releases.
start_case() {
  case_name=$1
  case_failures=0
  cases=$((cases + 1))
  case_dir=$work/case-$cases
  repo=$case_dir/repo
  export FAKE_GH=$case_dir/gh
  mkdir -p "$repo/backend/AnimeTracker.Api" "$FAKE_GH"
  echo '[]' > "$FAKE_GH/releases.json"
  : > "$FAKE_GH/calls"
  : > "$case_dir/out"
  git -C "$repo" init -q -b main
}

# Writes the project file: the real one, with its <Version> set to $1, or left out
# when $1 is "none".
set_version() {
  local line element='<Version>[^<]*</Version>'
  while IFS= read -r line || [[ -n $line ]]; do
    if [[ $line =~ $element ]]; then
      [[ $1 == none ]] && continue
      line="${line%%<Version>*}<Version>$1</Version>${line#*</Version>}"
    fi
    printf '%s\n' "$line"
  done < "$real_project" > "$repo/$project_path"
}

# Commits everything, a minute after the last commit, so that the order is certain.
commit() {
  tick=$((tick + 60))
  git -C "$repo" add -A
  GIT_AUTHOR_DATE="@$tick +0000" GIT_COMMITTER_DATE="@$tick +0000" \
    git -C "$repo" commit -q --allow-empty -m "$1"
}

# Merges branch $1 into the current one with a merge commit titled $2.
merge() {
  tick=$((tick + 60))
  GIT_AUTHOR_DATE="@$tick +0000" GIT_COMMITTER_DATE="@$tick +0000" \
    git -C "$repo" merge -q --no-ff -m "$2" "$1"
}

tag() { git -C "$repo" tag "$1"; }
sha_of() { git -C "$repo" rev-parse "$1"; }

# Sets the stand-in's releases, newest first, each as tag:latest, tag:draft or
# tag:older.
releases() {
  local item json='[]'
  for item in "$@"; do
    json=$(jq --arg tag "${item%%:*}" --arg state "${item#*:}" \
      '. + [{tagName: $tag, isLatest: ($state == "latest"), isDraft: ($state == "draft")}]' <<< "$json")
  done
  echo "$json" > "$FAKE_GH/releases.json"
}

# Runs the script as the workflow does: from the repository, with the pushed
# commit and the repository's name set, and the stand-in first on PATH.
run() {
  local sha
  sha=$(sha_of HEAD)
  status=0
  (cd "$repo" && GITHUB_SHA=$sha GITHUB_REPOSITORY=tester/scratch-repo PATH="$work/bin:$PATH" bash "$script") \
    > "$case_dir/out" 2>&1 || status=$?
}

# One check of the current case: what it checks, then a command that must succeed.
check() {
  local what=$1
  shift
  if "$@"; then
    passed=$((passed + 1))
  else
    failed=$((failed + 1))
    case_failures=$((case_failures + 1))
    echo "not ok - $case_name: $what"
  fi
}

end_case() {
  if (( case_failures == 0 )); then
    echo "ok - $case_name"
    return
  fi
  echo "    exit status: $status"
  sed 's/^/    | /' "$case_dir/out"
  echo "    gh calls:"
  sed 's/^/    | /' "$FAKE_GH/calls"
}

exits_with() { [[ $status == "$1" ]]; }
fails() { [[ $status != 0 ]]; }
says() { grep -qF -- "$1" "$case_dir/out"; }
no_gh_calls() { [[ ! -s $FAKE_GH/calls ]]; }
creates() { [[ $(grep -c '^\[release\] \[create\]' "$FAKE_GH/calls") == "$1" ]]; }
create_call() { grep '^\[release\] \[create\]' "$FAKE_GH/calls" || true; }
create_has() { [[ $(create_call) == *"$1"* ]]; }
create_lacks() { [[ $(create_call) != *"$1"* ]]; }
list_has() { [[ $(grep '^\[release\] \[list\]' "$FAKE_GH/calls" || true) == *"$1"* ]]; }
notes_are() { [[ -f $FAKE_GH/notes && $(cat "$FAKE_GH/notes") == "$1" ]]; }
one_line() { [[ -n $1 && $1 != *$'\n'* ]]; }

start_case "the first release"
set_version 1.0.0
commit "Start"
run
check "exits 0" exits_with 0
check "lists the repository's releases" list_has "[--repo] [tester/scratch-repo]"
check "leaves drafts out" list_has "[--exclude-drafts]"
check "creates one release" creates 1
check "tagged v1.0.0" create_has "[release] [create] [v1.0.0]"
check "in the repository" create_has "[--repo] [tester/scratch-repo]"
check "titled BetterMAL 1.0.0" create_has "[--title] [BetterMAL 1.0.0]"
check "with its notes on stdin" create_has "[--notes-file] [-]"
check "as the latest" create_has "[--latest]"
check "on the pushed commit" create_has "[--target] [$(sha_of HEAD)]"
check "making the tag" create_lacks "[--verify-tag]"
check "noted as the first release" notes_are "First release."
check "says what it publishes" says "Publishing v1.0.0."
end_case

start_case "the same version pushed again"
set_version 1.0.0
commit "Start"
run
first_status=$status
commit "Fix a typo in the README"
run
check "the first push publishes" [ "$first_status" = 0 ]
check "the second exits 0" exits_with 0
check "and says it is already released" says "v1.0.0 is already released."
check "so one release is made in all" creates 1
end_case

start_case "an unchanged version"
set_version 1.0.0
commit "Start"
tag v1.0.0
releases v1.0.0:latest
commit "Fix a typo in the README"
run
check "exits 0" exits_with 0
check "says it is already released" says "v1.0.0 is already released."
check "creates nothing" creates 0
end_case

start_case "a raised version, three commits since, one of them a merge"
set_version 1.0.0
commit "Start"
tag v1.0.0
releases v1.0.0:latest
set_version 1.1.0
commit "Add a calendar to the profile"
git -C "$repo" checkout -q -b side v1.0.0
echo "search" > "$repo/search.txt"
commit "Fix the search box"
git -C "$repo" checkout -q main
merge side "Merge branch 'side'"
run
check "exits 0" exits_with 0
check "creates one release" creates 1
check "tagged v1.1.0" create_has "[release] [create] [v1.1.0]"
check "on the pushed commit" create_has "[--target] [$(sha_of HEAD)]"
check "as the latest" create_has "[--latest]"
check "noted with the two titles, oldest first, and the comparison" notes_are "- Add a calendar to the profile
- Fix the search box

**Full changelog**: https://github.com/tester/scratch-repo/compare/v1.0.0...v1.1.0"
end_case

start_case "1.10.0 over a latest 1.9.0"
set_version 1.9.0
commit "Start"
tag v1.9.0
releases v1.9.0:latest
set_version 1.10.0
commit "Add the tenth feature"
run
check "exits 0" exits_with 0
check "creates v1.10.0" create_has "[release] [create] [v1.10.0]"
end_case

start_case "1.9.0 under a latest 1.10.0"
set_version 1.10.0
commit "Start"
tag v1.10.0
releases v1.10.0:latest
set_version 1.9.0
commit "Lower the version"
run
check "fails" fails
check "creates nothing" creates 0
check "names both numbers" says "::error::The version, 1.9.0, isn't higher than the latest release, 1.10.0."
end_case

start_case "a lower version"
set_version 1.1.0
commit "Start"
tag v1.1.0
releases v1.1.0:latest
set_version 1.0.5
commit "Fix a crash"
run
check "fails" fails
check "creates nothing" creates 0
check "names both numbers" says "::error::The version, 1.0.5, isn't higher than the latest release, 1.1.0."
end_case

arabic_indic=$(printf '\331\241.\331\240.\331\240')
for version in 1.1 1.1.0-beta none "" v1.1.0 1.1.0.0 1.1.x " 1.1.0" 1234567890.0.0 "$arabic_indic"; do
  start_case "a version that isn't three whole numbers: '$version'"
  set_version "$version"
  commit "Start"
  run
  check "fails" fails
  check "asks nothing of GitHub" no_gh_calls
  check "says what a version is" says "three whole numbers, such as 1.2.0."
  end_case
done

start_case "a tag made by hand"
set_version 1.0.0
commit "Start"
tag v1.0.0
releases v1.0.0:latest
set_version 1.1.0
commit "Add a calendar to the profile"
tag v1.1.0
commit "Fix a typo in the README"
run
check "exits 0" exits_with 0
check "creates one release" creates 1
check "for the tag" create_has "[release] [create] [v1.1.0]"
check "as it stands" create_has "[--verify-tag]"
check "without moving it" create_lacks "[--target]"
check "noted up to the tag" notes_are "- Add a calendar to the profile

**Full changelog**: https://github.com/tester/scratch-repo/compare/v1.0.0...v1.1.0"
end_case

start_case "gh failing to create the release"
set_version 1.0.0
commit "Start"
touch "$FAKE_GH/create-fails"
run
check "fails" fails
check "after trying once" creates 1
end_case

start_case "a draft of the version"
set_version 1.0.0
commit "Start"
tag v1.0.0
releases v1.1.0:draft v1.0.0:latest
set_version 1.1.0
commit "Add a calendar to the profile"
run
check "exits 0" exits_with 0
check "publishes the version all the same" create_has "[release] [create] [v1.1.0]"
end_case

start_case "a release whose tag reads as the same version"
set_version 2.0.0
commit "Start"
releases v2:latest
run
check "exits 0" exits_with 0
check "says it is already released" says "v2 is already released."
check "creates nothing" creates 0
end_case

start_case "a latest release whose tag isn't a version"
set_version 1.1.0
commit "Start"
releases spring-update:latest
run
check "fails" fails
check "creates nothing" creates 0
check "names the tag" says "::error::The latest release's tag, spring-update, isn't a version such as v1.2.0, so 1.1.0 can't be compared with it."
end_case

start_case "two <Version> elements"
set_version 1.1.0
echo '<!-- <Version>0.9.0</Version> -->' >> "$repo/$project_path"
commit "Start"
run
check "fails" fails
check "asks nothing of GitHub" no_gh_calls
check "says so" says "has more than one <Version>"
end_case

start_case "no GITHUB_SHA"
set_version 1.0.0
commit "Start"
status=0
(cd "$repo" && env -u GITHUB_SHA GITHUB_REPOSITORY=tester/scratch-repo PATH="$work/bin:$PATH" bash "$script") \
  > "$case_dir/out" 2>&1 || status=$?
check "fails" fails
check "asks nothing of GitHub" no_gh_calls
check "names it" says "GITHUB_SHA"
end_case

start_case "the real project file"
real_version=$(sed -n 's:.*<Version>\([0-9.]*\)</Version>.*:\1:p' "$real_project")
cp "$real_project" "$repo/$project_path"
commit "Start"
run
check "has one version" one_line "$real_version"
check "exits 0" exits_with 0
check "publishes its version" create_has "[release] [create] [v$real_version]"
end_case

echo
if (( failed == 0 )); then
  echo "All $passed checks in $cases cases passed."
else
  echo "$failed of $((passed + failed)) checks failed."
  exit 1
fi
