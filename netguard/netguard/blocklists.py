"""Built-in domain categories used by the DNS filter.

Each category maps to a set of base domains. A lookup is blocked when the
queried name equals a listed domain or is a subdomain of one (suffix match).
These lists are intentionally small and readable; users extend them with
their own custom entries from the UI.
"""

from __future__ import annotations

# Category key -> (human label, set of base domains)
CATEGORIES: dict[str, tuple[str, set[str]]] = {
    "social": (
        "Social media",
        {
            "facebook.com", "fbcdn.net", "instagram.com", "cdninstagram.com",
            "tiktok.com", "tiktokcdn.com", "snapchat.com", "sc-cdn.net",
            "twitter.com", "x.com", "t.co", "twimg.com",
            "reddit.com", "redd.it", "pinterest.com", "tumblr.com",
            "linkedin.com", "threads.net",
        },
    ),
    "video": (
        "Video / streaming",
        {
            "youtube.com", "youtu.be", "ytimg.com", "googlevideo.com",
            "netflix.com", "nflxvideo.net", "twitch.tv", "ttvnw.net",
            "vimeo.com",
        },
    ),
    "adult": (
        "Adult content",
        {
            "pornhub.com", "xvideos.com", "xnxx.com", "redtube.com",
            "youporn.com", "xhamster.com",
        },
    ),
    "ads": (
        "Ads & trackers",
        {
            "doubleclick.net", "googlesyndication.com", "googleadservices.com",
            "adservice.google.com", "ads.yahoo.com", "adnxs.com",
            "scorecardresearch.com", "quantserve.com", "taboola.com",
            "outbrain.com",
        },
    ),
    "gaming": (
        "Gaming",
        {
            "steampowered.com", "steamcommunity.com", "epicgames.com",
            "roblox.com", "rbxcdn.com", "ea.com", "riotgames.com",
        },
    ),
}


def category_label(key: str) -> str:
    entry = CATEGORIES.get(key)
    return entry[0] if entry else key


def normalize(domain: str) -> str:
    """Lower-case, strip a trailing dot and any leading 'www.'."""
    d = domain.strip().lower().rstrip(".")
    if d.startswith("www."):
        d = d[4:]
    return d


def is_blocked_by(name: str, base_domains: set[str]) -> bool:
    """True when *name* equals or is a subdomain of any base domain."""
    name = normalize(name)
    for base in base_domains:
        base = normalize(base)
        if name == base or name.endswith("." + base):
            return True
    return False
