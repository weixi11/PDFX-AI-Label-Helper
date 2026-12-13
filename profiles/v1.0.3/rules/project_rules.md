# Pipe note extraction rules

## Systems and materials

- Normalize the system by removing spaces and dots. Return a bare system such as CWP, RWP, WP or VP. The application adds (R) and underground suffixes.
- A main VP or V.P. qualified by (RWP) or (R.W.P.) is VP-RWP. An RWP main remains RWP. Do not apply this override to an unrelated branch.
- Read Ø, ø, Φ or a visually equivalent diameter marker only in clear pipe context. Keep system and diameter with their own route. Inherit a missing system or diameter only from the nearest compatible fragment of the same note.
- Explicit materials only: D.I. = DI, C.I. = CI, E.C.C.I. or E.C.I. = ECI, U.P.V.C. = UPVC (also undotted spellings). Otherwise use "". A change of material applies on its own side of the transition. Never carry one side's material to the other when it is unstated.

## Points and floor references

- Preserve literal A, B, F/A, T/A, F/B, T/B, H/L, L/L and U/G. Never collapse a boundary marker to A or B. Leave M/L as M/L and warn that its offset is undefined. Do not substitute H/L or L/L.
- TO, &, / and adjacency can connect endpoints. Read both directions. "AT L/L T/B" means L/L to T/B. Do not confuse the slash within a point or floor label with a separator.
- Keep only explicit floor anchors such as 19/F H/L. Use "" if none. Keep named floors, basements and omitted floors as drawn. A bracketed range like (5/F-20/F) never supplies an anchor or changes the selected scope.
- Without a selected scope, endpoints refer to one floor. In a selected scope F/A and T/A refer to its top, F/B and T/B to its bottom, even near an internal anchor. A bare H/L or L/L without an anchor uses the selected top floor. Preserve explicit anchors outside the scope and warn rather than moving them.
- A note ending with only F/A or only T/A, e.g. Ø50 CHWR F/A, is a valid single-end exception. Keep the stated marker and leave the other endpoint empty without warning. This exception never applies to a cropped, obscured, incomplete or ambiguous second point, a dangling connector or a stated pair.

## Splitting independent routes

- ENLARGE and REDUCE require separate diameter-specific segments. For a simple change without another stated transition point use H/L. Ø100 WP F/A ENLARGE Ø150 T/B gives 100 F/A to H/L then 150 H/L to T/B. Ø150 WP F/B REDUCE Ø100 T/A gives 150 F/B to H/L then 100 H/L to T/A. Keep every marked diameter. Warn if the transition floor is unclear.
- UP AS VP adds a separate VP route. Start it at the main route's H/L or L/L anchor. Inherit its floor for an unqualified H/L or L/L end only, never for a boundary marker. For "Ø80 WP AT 19/F H/L T/B & UP AS VP TO 20/F H/L", emit WP 19/F H/L to T/B and VP 19/F H/L to 20/F H/L. If the VP ends at T/A, keep T/A.
- H/L to U/G and U/G to H/L both require an above segment H/L to L/L and a below segment L/L to U/G. Keep the same explicit floor at the split. L/L to U/G alone has only the below segment.
- For "Ø100 E.C.C.I. WP H/L & CHANGE TO Ø100 D.I. TO U/G" use above WP ECI H/L to L/L, then below WP DI L/L to U/G. With an explicit F/A instead of H/L, keep F/A as the above start. Missing or conflicting transition data must be flagged, never guessed.
