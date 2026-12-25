#!/usr/bin/env bash
# Copies the current rule cards from a clone of charts-pro-ai-skills into deploy/cards (git-ignored: they are confidential).
#   deploy/sync-cards.sh [path to the clone]        default: ../charts-pro-ai-skills
# Then restart the api container.
#
# Left out on purpose:
#   00-inspector.md, verify.md  general instructions with their own answer format; the app has its own version in Prompts.cs
#   05-site-facts.md            facts about one building (Biograpi); they belong in cards/projects/<project id>.md of that project only
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
from=${1:-$here/../../charts-pro-ai-skills}/skills-v2
cards=("$from"/[1-9][0-9]-*.md)
[ -f "${cards[0]}" ] || { echo "No rule cards in $from" >&2; exit 1; }
mkdir -p "$here/cards"
rm -f "$here"/cards/[1-9][0-9]-*.md
cp "${cards[@]}" "$here/cards/"
echo "$(cat "$here"/cards/*.md | grep -cE '^\| [A-Z]{3}-[0-9]{2} ') rules in ${#cards[@]} files copied to deploy/cards"
