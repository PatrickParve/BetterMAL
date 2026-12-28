#!/usr/bin/env bash
# Publishes BetterMAL's version as a GitHub release when it has no release yet.
# .github/workflows/release.yml runs it on every push to main once the checks have
# passed, and guides/DEVELOPMENT.md ("Making a release") says how it is used.
#
# The version is <Version> in the backend's project file. A push that leaves it as
# it was publishes nothing. A version that can't be released, because it isn't
# three whole numbers or isn't higher than the latest release, fails the run, so
# the mistake shows in the Actions tab.
#
# It runs in a checkout with the whole history and every tag, reads GITHUB_SHA
# (the pushed commit) and GITHUB_REPOSITORY (owner/name), and calls only git and
# gh, which takes its token from GH_TOKEN.
set -euo pipefail

# So that [0-9] means the digits 0 to 9 and nothing else.
export LC_ALL=C

: "${GITHUB_SHA:?names the pushed commit, and must be set}"
: "${GITHUB_REPOSITORY:?names the repository as owner/name, and must be set}"

top=$(git rev-parse --show-toplevel)
cd "$top"
project_file=backend/AnimeTracker.Api/AnimeTracker.Api.csproj

# Ends the run with a message, which the run's page also shows as an error.
fail() {
  echo "::error::$1"
  exit 1
}

# Reads a tag or a version as the app does: an optional v, then one to three whole
# numbers of at most nine digits, a missing one counting as 0. Sets major, minor
# and patch, or fails when the text isn't a version.
read_version() {
  local pattern='^[vV]?([0-9]{1,9})(\.([0-9]{1,9}))?(\.([0-9]{1,9}))?$'
  [[ $1 =~ $pattern ]] || return 1
  major=$((10#${BASH_REMATCH[1]}))
  minor=$((10#${BASH_REMATCH[3]:-0}))
  patch=$((10#${BASH_REMATCH[5]:-0}))
}

# Succeeds when version $1.$2.$3 is higher than $4.$5.$6: the first numbers decide,
# then the second, then the third, each compared as a number.
is_higher() {
  (( $1 > $4 )) && return 0
  (( $1 < $4 )) && return 1
  (( $2 > $5 )) && return 0
  (( $2 < $5 )) && return 1
  (( $3 > $6 ))
}

# 1. The version: one <Version> in the project file, three whole numbers.
[[ -f $project_file ]] || fail "Can't find $project_file, which holds the version."
element='<Version>([^<]*)</Version>'
version=""
found=0
while IFS= read -r line || [[ -n $line ]]; do
  if [[ $line =~ $element ]]; then
    version=${BASH_REMATCH[1]}
    found=$((found + 1))
  fi
done < "$project_file"

if (( found == 0 )) || [[ -z $version ]]; then
  fail "AnimeTracker.Api.csproj gives no version. Set <Version> to three whole numbers, such as 1.2.0."
fi
if (( found > 1 )); then
  fail "AnimeTracker.Api.csproj has more than one <Version>. Keep one, set to three whole numbers, such as 1.2.0."
fi
three_numbers='^[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}$'
if [[ ! $version =~ $three_numbers ]]; then
  fail "The version in AnimeTracker.Api.csproj, $version, isn't three whole numbers, such as 1.2.0."
fi
read_version "$version"
new_major=$major new_minor=$minor new_patch=$patch
tag="v$version"

# 2. Stop if this version is already released, which is where nearly every push
# ends. A release counts when its tag reads as the same version. Drafts are left
# out, since they aren't published.
releases=$(gh release list --repo "$GITHUB_REPOSITORY" --exclude-drafts --limit 1000 \
  --json tagName,isLatest --jq '.[] | "\(.isLatest) \(.tagName)"')

latest_tag=""
while read -r is_latest release_tag; do
  [[ -n $release_tag ]] || continue
  if read_version "$release_tag" &&
    (( major == new_major && minor == new_minor && patch == new_patch )); then
    echo "$release_tag is already released."
    exit 0
  fi
  if [[ $is_latest == true ]]; then
    latest_tag=$release_tag
  fi
done <<< "$releases"

# 3. The version has to be higher than the latest release's. The first release
# has none to compare with.
if [[ -n $latest_tag ]]; then
  if ! read_version "$latest_tag"; then
    fail "The latest release's tag, $latest_tag, isn't a version such as v1.2.0, so $version can't be compared with it."
  fi
  if ! is_higher "$new_major" "$new_minor" "$new_patch" "$major" "$minor" "$patch"; then
    fail "The version, $version, isn't higher than the latest release, $major.$minor.$patch."
  fi
fi

# 4. The notes: the titles of the commits since the latest release, oldest first
# and merges left out, then a link comparing the two releases. A tag of this
# version made by hand is released as it stands, so the notes end at it.
if git rev-parse -q --verify "refs/tags/$tag" > /dev/null; then
  hand_made_tag=true
  release_commit="refs/tags/$tag"
else
  hand_made_tag=false
  release_commit=$GITHUB_SHA
fi

if [[ -z $latest_tag ]]; then
  notes="First release."
else
  titles=$(git log --reverse --no-merges --format='- %s' "refs/tags/$latest_tag..$release_commit")
  notes="$titles

**Full changelog**: https://github.com/$GITHUB_REPOSITORY/compare/$latest_tag...$tag"
fi

# 5. Publish it as the latest release: from the hand-made tag, which is never
# moved, or with a new tag on the pushed commit.
args=(release create "$tag" --repo "$GITHUB_REPOSITORY" --title "BetterMAL $version"
  --notes-file - --latest)
if [[ $hand_made_tag == true ]]; then
  args+=(--verify-tag)
else
  args+=(--target "$GITHUB_SHA")
fi

echo "Publishing $tag."
gh "${args[@]}" <<< "$notes"
