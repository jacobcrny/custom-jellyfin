#!/usr/bin/env python3
"""Generate the throwaway validation media library for the Jellyfin 12.4
test instance (Watchwise ticket #2 / issue #2).

Creates deterministic test clips (ffmpeg ``testsrc``) plus NFO metadata
files under a media root that the ``jellyfin-validation`` container mounts
read-only at ``/media``:

    <media-root>/movies/<Title>.mp4 + <Title>.nfo          (10 movies)
    <media-root>/tvshows/<Title>/tvshow.nfo                (3 series)
    <media-root>/tvshows/<Title>/Season NN/<Title> SxxEyy.mp4 + .nfo (12 eps)

NFO mappings confirmed empirically against Jellyfin 12.4 (see README.md):
``<rating>`` -> CommunityRating, ``<genre>`` -> Genres (one element per
genre), ``<year>`` -> ProductionYear, ``<plot>`` -> Overview, and episode
``<title>`` renames the episode.  Ratings deliberately straddle the 7.0
"good" bar used by Watchwise.

Usage:
    python3 make_media.py [--media-root DIR] [--clip-seconds N] [--keep]

By default the ``movies/`` and ``tvshows/`` trees under the media root are
wiped and regenerated so every run is deterministic; ``--keep`` leaves
existing files in place (incremental mode).  Requires ffmpeg on PATH.
"""

from __future__ import annotations

import argparse
import shutil
import subprocess
import sys
from pathlib import Path
from xml.sax.saxutils import escape

DEFAULT_MEDIA_ROOT = "/tmp/opencode/jellyfin-throwaway/media"

# ---------------------------------------------------------------------------
# Library plan (imported by seed_instance.py -- keep in sync with README.md).
# ---------------------------------------------------------------------------

MOVIES = [
    {"title": "Midnight Hollow", "year": 2023, "genres": ["Horror"], "rating": 8.2,
     "plot": "A hotel caretaker discovers the building remembers every guest."},
    {"title": "The Crawling Dark", "year": 2021, "genres": ["Horror"], "rating": 6.4,
     "plot": "Six campers join a seance that should have stayed buried."},
    {"title": "Fright Feed", "year": 2020, "genres": ["Horror"], "rating": 5.5,
     "plot": "A true-crime streamer broadcasts her final episode live."},
    {"title": "Laughing Loudly", "year": 2024, "genres": ["Comedy"], "rating": 7.8,
     "plot": "Two rival roast comics are forced to share a road trip."},
    {"title": "Office Fools", "year": 2019, "genres": ["Comedy"], "rating": 5.9,
     "plot": "An intern accidentally gets promoted past the executive team."},
    {"title": "Neon Horizon", "year": 2025, "genres": ["Sci-Fi"], "rating": 8.9,
     "plot": "The first city-scale AI wakes up mid-election night."},
    {"title": "Orbital Drift", "year": 2022, "genres": ["Sci-Fi"], "rating": 6.8,
     "plot": "A salvage crew towed a derelict station that tows them back."},
    {"title": "Gravity's Children", "year": 2024, "genres": ["Sci-Fi", "Drama"], "rating": 8.0,
     "plot": "Born off-world, twin settlers must choose which planet is home."},
    {"title": "Paper Planes", "year": 2021, "genres": ["Drama"], "rating": 7.4,
     "plot": "A grounded pilot rebuilds her life one glider at a time."},
    {"title": "The Last Round", "year": 2023, "genres": ["Action"], "rating": 7.1,
     "plot": "A retiring boxer trains the fighter who will replace her."},
]

SERIES = [
    {"title": "Asylum Shadows", "year": 2022, "genres": ["Horror"], "rating": 8.5,
     "plot": "An night-shift orderly documents what the asylum really does.",
     "seasons": [
         {"number": 1, "episodes": [
             {"number": 1, "title": "The Welcome Desk"},
             {"number": 2, "title": "Ward B"},
             {"number": 3, "title": "Quiet Hours"},
             {"number": 4, "title": "Discharge"},
         ]},
     ]},
    {"title": "Punchline City", "year": 2024, "genres": ["Comedy"], "rating": 6.2,
     "plot": "The open-mic circuit is brutal and the coffee is worse.",
     "seasons": [
         {"number": 1, "episodes": [
             {"number": 1, "title": "Open Mic Night"},
             {"number": 2, "title": "The Heckler"},
             {"number": 3, "title": "Bombing"},
         ]},
     ]},
    {"title": "Red Planet Station", "year": 2023, "genres": ["Sci-Fi"], "rating": 7.9,
     "plot": "A half-built Mars station keeps losing one crew member per season.",
     "seasons": [
         {"number": 1, "episodes": [
             {"number": 1, "title": "Launch Day"},
             {"number": 2, "title": "Dust Storm"},
             {"number": 3, "title": "Homecoming"},
         ]},
         {"number": 2, "episodes": [
             {"number": 1, "title": "New Terraform"},
             {"number": 2, "title": "The Long Night"},
         ]},
     ]},
]


# ---------------------------------------------------------------------------
# NFO builders
# ---------------------------------------------------------------------------

def _xml_doc(root: str, body_lines: list[str]) -> str:
    lines = ['<?xml version="1.0" encoding="UTF-8" standalone="yes"?>', f"<{root}>"]
    lines.extend(f"  {line}" for line in body_lines)
    lines.append(f"</{root}>")
    return "\n".join(lines) + "\n"


def movie_nfo(movie: dict) -> str:
    body = [f"<title>{escape(movie['title'])}</title>", f"<year>{movie['year']}</year>"]
    body += [f"<genre>{escape(g)}</genre>" for g in movie["genres"]]
    body += [f"<rating>{movie['rating']}</rating>", f"<plot>{escape(movie['plot'])}</plot>"]
    return _xml_doc("movie", body)


def series_nfo(series: dict) -> str:
    body = [f"<title>{escape(series['title'])}</title>", f"<year>{series['year']}</year>"]
    body += [f"<genre>{escape(g)}</genre>" for g in series["genres"]]
    body += [f"<rating>{series['rating']}</rating>", f"<plot>{escape(series['plot'])}</plot>"]
    return _xml_doc("tvshow", body)


def episode_nfo(show: str, season: int, episode: dict) -> str:
    title = episode["title"]
    body = [
        f"<title>{escape(title)}</title>",
        f"<season>{season}</season>",
        f"<episode>{episode['number']}</episode>",
        f"<plot>{escape(title)} - episode {episode['number']} of season {season} of {show}.</plot>",
    ]
    return _xml_doc("episodedetails", body)


# ---------------------------------------------------------------------------
# Clip generation
# ---------------------------------------------------------------------------

def make_clip(path: Path, seconds: int, freq: int) -> None:
    """Deterministic 320x240 test pattern clip with a tone (no randomness)."""
    cmd = [
        "ffmpeg", "-y", "-loglevel", "error",
        "-f", "lavfi", "-i", f"testsrc=duration={seconds}:size=320x240:rate=24",
        "-f", "lavfi", "-i", f"sine=frequency={freq}:duration={seconds}",
        "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
        "-c:a", "aac", "-shortest", str(path),
    ]
    subprocess.run(cmd, check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate validation media + NFOs.")
    parser.add_argument("--media-root", default=DEFAULT_MEDIA_ROOT,
                        help=f"media root (default: {DEFAULT_MEDIA_ROOT})")
    parser.add_argument("--clip-seconds", type=int, default=4,
                        help="clip duration in seconds (default: 4)")
    parser.add_argument("--keep", action="store_true",
                        help="keep existing files instead of wiping movies/ and tvshows/")
    args = parser.parse_args()

    if shutil.which("ffmpeg") is None:
        print("error: ffmpeg not found on PATH", file=sys.stderr)
        return 1

    root = Path(args.media_root)
    movies_dir = root / "movies"
    tv_dir = root / "tvshows"

    if not args.keep:
        shutil.rmtree(movies_dir, ignore_errors=True)
        shutil.rmtree(tv_dir, ignore_errors=True)
    movies_dir.mkdir(parents=True, exist_ok=True)
    tv_dir.mkdir(parents=True, exist_ok=True)

    # Movies: deterministic tone per index so clips are distinguishable.
    for i, movie in enumerate(MOVIES):
        clip = movies_dir / f"{movie['title']}.mp4"
        if not (args.keep and clip.exists()):
            make_clip(clip, args.clip_seconds, 300 + (i % 12) * 25)
        (movies_dir / f"{movie['title']}.nfo").write_text(movie_nfo(movie), encoding="utf-8")

    # Series + episodes.
    ep_index = 0
    for series in SERIES:
        show_dir = tv_dir / series["title"]
        show_dir.mkdir(parents=True, exist_ok=True)
        (show_dir / "tvshow.nfo").write_text(series_nfo(series), encoding="utf-8")
        for season in series["seasons"]:
            season_dir = show_dir / f"Season {season['number']:02d}"
            season_dir.mkdir(parents=True, exist_ok=True)
            for episode in season["episodes"]:
                ep_index += 1
                stem = f"{series['title']} S{season['number']:02d}E{episode['number']:02d}"
                clip = season_dir / f"{stem}.mp4"
                if not (args.keep and clip.exists()):
                    make_clip(clip, args.clip_seconds, 300 + (ep_index % 12) * 25)
                (season_dir / f"{stem}.nfo").write_text(
                    episode_nfo(series["title"], season["number"], episode),
                    encoding="utf-8")

    n_episodes = sum(len(s["episodes"]) for sr in SERIES for s in sr["seasons"])
    print(f"media root : {root}")
    print(f"movies     : {len(MOVIES)}")
    print(f"series     : {len(SERIES)} ({n_episodes} episodes)")
    print(f"clips      : {args.clip_seconds}s each"
          + (" (kept existing)" if args.keep else " (regenerated)"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
