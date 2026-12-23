#!/usr/bin/env bash
# Waits until no other branch's deploy eve run that started before this one is still unfinished, so branches deploy to evetest one at a time
# in the order they were pushed; prod's runs on main are left out, since prod is another instance with its own queue.
# decision-branches-take-turns-on-the-test-instance
# Usage: wait-for-test-instance.sh <owner/repo> <this run's id>
set -euo pipefail

repository="$1"
own_run="$2"
longest_wait_seconds="${WAIT_FOR_TEST_INSTANCE_SECONDS:-6000}"
between_looks_seconds=20

own_created=$(gh api "repos/$repository/actions/runs/$own_run" --jq '.created_at')
# A run left queued with no job for longer than any deploy takes is one GitHub lost, as three from December 20 and 21 were, and is not waited on.
oldest_counted=$(date -u -d "$own_created - 3 hours" +%Y-%m-%dT%H:%M:%SZ)
started=$(date +%s)
elapsed() { local seconds=$(( $(date +%s) - started )); printf '%d:%02d' $(( seconds / 60 )) $(( seconds % 60 )); }

while true; do
  # Every unfinished run of this workflow on a branch, created before this one and within three hours of it; a tie on the second goes to the lower run id.
  # Asked in one question, since a run moving from pending to in progress between a question for each was in neither answer.
  ahead=$(gh api "repos/$repository/actions/workflows/deploy-eve.yml/runs?per_page=100" \
    --jq ".workflow_runs[] | select(.status != \"completed\" and .head_branch != \"main\" and .id != $own_run and .created_at > \"$oldest_counted\") | select(.created_at < \"$own_created\" or (.created_at == \"$own_created\" and .id < $own_run)) | \"\(.id) \(.head_branch)\"" | sort -u) \
    || ahead="0 unread" # a question GitHub did not answer is asked again, never read as nobody ahead

  if [ -z "$ahead" ]; then
    echo "Test instance: free, elapsed $(elapsed)"
    exit 0
  fi

  waited=$(( $(date +%s) - started ))
  if [ "$waited" -ge "$longest_wait_seconds" ]; then
    echo "::error::Test instance: still behind $(echo "$ahead" | awk '{print $2}' | paste -sd, - | sed 's/,/, /g'), elapsed $(elapsed)"
    exit 1
  fi

  echo "Test instance: behind $(echo "$ahead" | awk '{print $2}' | paste -sd, - | sed 's/,/, /g'), elapsed $(elapsed)"
  sleep "$between_looks_seconds"
done
