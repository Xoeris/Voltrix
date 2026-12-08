#!/usr/bin/env bash
# V3: fifty numbered scenes to choose from (10 topics, variants A to E), with V1's soundtrack.
# SHOWCASER_MUSIC= (empty) plays silently.
#   --pick-2,5,9   play only these numbers, in this order
#   --no-label     hide the number in the corner while previewing (renders never have it)
#   --splits       when rendering, one file per scene in a new folder
# Everything else is as in Preview-Showcaser.sh (--fullscreen, --render-..., --output).
exec "$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)/Preview-Showcaser.sh" "$@" --v3
