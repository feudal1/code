"""
Verify chain wrap angle formula and recalculate
"""
import math

a = 120.0; p = 12.7; Z = 11
D = p / math.sin(math.pi / Z)
R = D / 2
h_test = 121.5

half_a = a / 2
diag = math.sqrt(half_a**2 + h_test**2)
theta = math.atan(h_test / half_a)

print("=" * 80)
print("WRAP ANGLE VERIFICATION (h = 121.5mm)")
print("=" * 80)

# Compare formulas
formulas = {
    "A (old code)": (math.pi - 2*theta, 2*theta),
    "B (user 532.6)": (theta, 2*math.pi - 2*theta),
    "C (pi+2theta)": (math.pi + 2*theta, 2*math.pi - 2*theta),
}

for name, (wu, wb) in formulas.items():
    arc = 2*wu*R + wb*R
    total = a + 2*diag + arc
    print(f"  {name}: wrap_u={math.degrees(wu):.1f} deg, wrap_b={math.degrees(wb):.1f} deg -> arc={arc:.1f}, total={total:.1f}mm, links={total/p:.1f}")

# Key insight: Formula B gives 532.6 (matches user)
# Because arc = 2*theta*R + (2pi-2*theta)*R = 2*pi*R (constant!)
print(f"\n  Formula B arc = 2*pi*R = {2*math.pi*R:.1f} mm (constant for any h!)")

# Physical verification of wrap angles
print(f"\n{'='*80}")
print("PHYSICAL ANALYSIS")
print("=" * 80)
print(f"""
At upper sprocket A (center at origin), chain tangent points:
  - Top chain (to B): tangent at 90 deg (top of circle)
  - Diagonal chain (to C): tangent at 90+theta = {90+math.degrees(theta):.1f} deg

Chain wraps CCW from 90 to {90+math.degrees(theta):.1f} (short arc through left side):
  wrap_upper = theta = {math.degrees(theta):.2f} deg

At bottom sprocket C, chain tangent points:
  - From A: tangent at 153.7 deg (upper-left of C)
  - To B: tangent at 26.3 deg (upper-right of C)

Chain wraps CCW from 153.7 through 270 (bottom) to 26.3+360=386.3:
  wrap_bottom = 360 - 2*theta = {360-2*math.degrees(theta):.2f} deg

Total arc = 2*theta*R + (2*pi-2*theta)*R = 2*pi*R = {2*math.pi*R:.1f} mm
""")

# Simplified formula
print("=" * 80)
print("SIMPLIFIED FORMULA")
print("=" * 80)
print(f"""
Since total arc = 2*pi*R (constant), the chain length is simply:

  L = a + 2*sqrt((a/2)^2 + h^2) + 2*pi*R
  
To find h from chain length L:
  h = sqrt(((L - a - 2*pi*R) / 2)^2 - (a/2)^2)
""")

# Recalculate table
print("=" * 80)
print("RECALCULATED TABLE")
print("=" * 80)
print(f"{'Links':<6} {'Length':<10} {'h(mm)':<12} {'diag':<12} {'arc':<10}")
print("-" * 55)

arc_const = 2 * math.pi * R
for n in range(30, 60):
    L = n * p
    remainder = L - a - arc_const
    if remainder <= 0:
        continue
    half_diag = remainder / 2
    h_sq = half_diag**2 - half_a**2
    if h_sq <= 0:
        continue
    h_val = math.sqrt(h_sq)
    diag_val = half_diag  # sqrt(half_a^2 + h^2) = remainder/2
    marker = " <--" if 80 <= h_val <= 150 else ""
    if 50 <= h_val <= 200:
        print(f"{n:<6} {L:<10.1f} {h_val:<12.3f} {diag_val:<12.3f} {arc_const:<10.1f}{marker}")
