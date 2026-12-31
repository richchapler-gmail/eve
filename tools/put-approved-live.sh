#!/usr/bin/env bash
# Puts each pull request the owner approved, by his own press or by what he had already asked for, in the line that goes live, once, and only as it stood when he was asked. Every line it is given is
# a number, a time and an item, checked here and used as nothing else. Usage: put-approved-live.sh <owner/repo> <file of lines> <file to say what was done in, + for in line and - for left where it is>
# decision-a-press-puts-its-pull-request-in-line
set -euo pipefail
repository=$1 approved=$2 told=$3
: > "$told"
joined=0

stays() { echo "$1"; echo "- $1" >> "$told"; }
graph() { gh api graphql -f query="mutation(\$id: ID!) { $1 }" -f id="$2" --silent; }

while read -r pull asked item; do
  [[ $pull =~ ^[1-9][0-9]{0,5}$ && $asked =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ && $item =~ ^q-[0-9a-f]{4,32}$ ]] || continue
  found=$(gh api "repos/$repository/pulls/$pull" --jq '[.state, .draft, (.auto_merge != null), .base.ref, (.head.repo.full_name // "none"), .head.sha, .node_id] | join(" ")') || { stays "#$pull was approved and could not be read"; continue; }
  read -r state draft armed base from commit id <<< "$found"
  # Closed is live already or dropped, and armed is in line already, so there is nothing to say of either.
  [ "$state" = open ] && [ "$armed" = false ] || continue
  if [ "$base" != main ] || [ "$from" != "$repository" ]; then stays "#$pull was approved and is not a change of ours to main, so it stays"; continue; fi
  # What was built by the time he was asked is what he said yes to; anything pushed since is a new question. A change that failed on its own stays too.
  built=$(gh api "repos/$repository/commits/$commit/check-runs?check_name=built&filter=latest" --jq '[.check_runs[] | select(.conclusion == "success") | .completed_at] | min // ""') || built=""
  if [ -z "$built" ]; then stays "#$pull was approved and its newest commit has not passed build and test, so it stays"; continue; fi
  if [[ $built > $asked ]]; then stays "#$pull was approved and has changed since the owner was asked, so it needs a new yes"; continue; fi
  if [ "$draft" = true ] && ! graph 'markPullRequestReadyForReview(input: {pullRequestId: $id}) { clientMutationId }' "$id"; then stays "#$pull was approved and GitHub would not take it out of draft"; continue; fi
  if graph "enablePullRequestAutoMerge(input: {pullRequestId: \$id, mergeMethod: MERGE, expectedHeadOid: \"$commit\"}) { clientMutationId }" "$id"; then
    echo "#$pull is in line"; echo "+ #$pull is in line to go live, by the owner's yes" >> "$told"
    joined=$((joined + 1))
  else
    stays "#$pull was approved and GitHub would not put it in line"
  fi
done < "$approved"

# What this token does starts no workflow, so the line is told to look.
[ "$joined" -eq 0 ] || gh api -X POST "repos/$repository/actions/workflows/level-branches.yml/dispatches" -f ref=main
