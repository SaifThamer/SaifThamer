"""Client access control for the DNS resolver.

Only clients whose IP falls inside an allowed network may be served. This keeps
the resolver from acting as an open resolver (an amplification/abuse vector)
when it is bound to a public-facing address.
"""

from __future__ import annotations

import ipaddress
from functools import lru_cache


@lru_cache(maxsize=256)
def _network(cidr: str):
    return ipaddress.ip_network(cidr, strict=False)


def ip_allowed(ip: str, cidrs: list[str] | tuple[str, ...]) -> bool:
    """True if *ip* is inside any of *cidrs*. Unparseable inputs are denied."""
    try:
        addr = ipaddress.ip_address(ip)
    except ValueError:
        return False
    for cidr in cidrs:
        try:
            if addr in _network(cidr):
                return True
        except ValueError:
            continue
    return False
