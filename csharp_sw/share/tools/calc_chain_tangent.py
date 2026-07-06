"""
Chain length calculation - proper tangent geometry analysis
Verify: L = a + 2*sqrt((a/2)^2 + h^2) + 2*pi*R
"""
import math

a = 120.0    # upper center distance (mm)
p = 12.7     # chain pitch (mm)
Z = 11       # teeth
D = p / math.sin(math.pi / Z)
R = D / 2
h = 121.5    # test vertical distance

half_a = a / 2
theta = math.atan(h / half_a)
theta_deg = math.degrees(theta)
center_dist_AC = math.sqrt(half_a**2 + h**2)

print("=" * 90)
print("TANGENT GEOMETRY ANALYSIS")
print("=" * 90)
print(f"\nParameters: a={a}, p={p}, Z={Z}, D={D:.4f}, R={R:.4f}")
print(f"Test h = {h}mm, theta = {theta_deg:.2f} deg")

# ===== Tangent points on each sprocket =====
print(f"\n--- TANGENT POINTS ON EACH SPROCKET ---")
print(f"\nSprocket A (upper-left, center at origin):")
print(f"  Top chain (to B): horizontal, tangent at 90 deg (top of circle)")
print(f"  Diagonal chain (to C): direction ({half_a}, {h}), angle={theta_deg:.2f} deg below horizontal")
print(f"    Left normal: (-{h}, {half_a}), angle = {90+theta_deg:.2f} deg")
print(f"    Tangent point at {90+theta_deg:.2f} deg on pitch circle")
print(f"  Wrap (CCW from 90 to {90+theta_deg:.2f}): {theta_deg:.2f} deg = {theta:.4f} rad")

print(f"\nSprocket B (upper-right, by symmetry):")
print(f"  Wrap = {theta_deg:.2f} deg = {theta:.4f} rad")

# Bottom sprocket tangent points
# Chain A->C direction: (half_a, h), normalized
norm_AC = center_dist_AC
dx_AC = half_a / norm_AC
dy_AC = h / norm_AC
# Left normal (outward from chain line):
nx_left = -dy_AC
ny_left = dx_AC
angle_left = math.degrees(math.atan2(ny_left, nx_left))

# Chain C->B direction: (half_a, -h), normalized  
dx_CB = half_a / norm_AC
dy_CB = -h / norm_AC
# Right normal (outward from chain line, pointing away from triangle):
nx_right = dy_CB  # = -h/norm
ny_right = -dx_CB  # = -half_a/norm
# Wait, let me think about which normal points to the outer side

# For the C->B chain, the outer side (away from triangle interior) is to the RIGHT
# Right normal of direction (dx, dy) = (dy, -dx)
nx_right = dy_CB   # = -h/norm_AC
ny_right = -dx_CB  # = -half_a/norm_AC
angle_right = math.degrees(math.atan2(ny_right, nx_right))

# The chain wraps the TOP of C (short arc)
# Tangent point from A->C chain: angle_left
# Tangent point from C->B chain: angle_right
# Short arc from angle_left CCW to angle_right

print(f"\nSprocket C (bottom, center at origin):")
print(f"  Chain from A: direction ({dx_AC:.4f}, {dy_AC:.4f})")
print(f"    Outward normal: ({nx_left:.4f}, {ny_left:.4f}) -> angle {angle_left:.2f} deg")
print(f"    Tangent point at {angle_left:.2f} deg")
print(f"  Chain to B: direction ({dx_CB:.4f}, {dy_CB:.4f})")
print(f"    Outward normal: ({nx_right:.4f}, {ny_right:.4f}) -> angle {angle_right:.2f} deg")
print(f"    Tangent point at {angle_right:.2f} deg")

# Short arc (CCW from angle_left to angle_right through top)
wrap_b_short = (angle_right - angle_left) % 360
wrap_b_long = 360 - wrap_b_short
print(f"  Short arc (through top): {wrap_b_short:.2f} deg")
print(f"  Long arc (through bottom): {wrap_b_long:.2f} deg")
print(f"  Chain wraps TOP (short arc): {wrap_b_short:.2f} deg = {math.radians(wrap_b_short):.4f} rad")

# ===== Straight segment lengths =====
print(f"\n--- STRAIGHT SEGMENT LENGTHS (tangent to tangent) ---")

# Top segment: tangent point on A at (0, R), tangent point on B at (0, R) relative to B
# Both at height R above center line, separated by distance a
straight_top = a
print(f"  Top (A->B): tangent at ({0}, {R:.3f}) to ({a}, {R:.3f})")
print(f"    Length = {straight_top:.3f} mm (= center distance a)")

# Diagonal A->C: tangent point on A at angle (90+theta), on C at angle (180-theta)
# Tangent point on A: R*(cos(90+theta), sin(90+theta)) = R*(-sin(theta), cos(theta))
tp_A_x = R * math.cos(math.radians(90 + theta_deg))
tp_A_y = R * math.sin(math.radians(90 + theta_deg))
# Tangent point on C: R*(cos(angle_left), sin(angle_left))
tp_C_x = R * math.cos(math.radians(angle_left))
tp_C_y = R * math.sin(math.radians(angle_left))
# Distance between tangent points
straight_AC = math.sqrt((tp_C_x - (tp_A_x + half_a))**2 + (tp_C_y - (tp_A_y - h))**2)
# Wait, need to account for sprocket positions
# A is at (-half_a, 0) = (-60, 0), C is at (0, h) = (0, 121.5)
# Tangent point on A in world coords: (-60 + tp_A_x, 0 + tp_A_y)
# Tangent point on C in world coords: (0 + tp_C_x, h + tp_C_y)
tp_A_world = (-half_a + tp_A_x, tp_A_y)
tp_C_world = (tp_C_x, h + tp_C_y)
straight_AC_world = math.sqrt((tp_C_world[0] - tp_A_world[0])**2 + (tp_C_world[1] - tp_A_world[1])**2)

print(f"\n  Diagonal (A->C):")
print(f"    Tangent point on A: ({tp_A_x:.3f}, {tp_A_y:.3f}) local = ({tp_A_world[0]:.3f}, {tp_A_world[1]:.3f}) world")
print(f"    Tangent point on C: ({tp_C_x:.3f}, {tp_C_y:.3f}) local = ({tp_C_world[0]:.3f}, {tp_C_world[1]:.3f}) world")
print(f"    Straight length = {straight_AC_world:.3f} mm")
print(f"    Center distance = {center_dist_AC:.3f} mm")
print(f"    Difference = {abs(straight_AC_world - center_dist_AC):.6f} mm")

# ===== Arc lengths =====
print(f"\n--- ARC LENGTHS ---")
wrap_u_rad = theta  # upper sprocket wrap
wrap_b_rad = math.radians(wrap_b_short)  # bottom sprocket wrap (short arc)

arc_upper = wrap_u_rad * R
arc_bottom = wrap_b_rad * R
total_arc = 2 * arc_upper + arc_bottom

print(f"  Upper wrap: {math.degrees(wrap_u_rad):.2f} deg = {wrap_u_rad:.4f} rad")
print(f"  Upper arc: {wrap_u_rad:.4f} * {R:.4f} = {arc_upper:.3f} mm")
print(f"  Bottom wrap: {wrap_b_short:.2f} deg = {wrap_b_rad:.4f} rad")
print(f"  Bottom arc: {wrap_b_rad:.4f} * {R:.4f} = {arc_bottom:.3f} mm")
print(f"  Total arc: 2*{arc_upper:.3f} + {arc_bottom:.3f} = {total_arc:.3f} mm")
print(f"  2*pi*R = {2*math.pi*R:.3f} mm")
print(f"  Match: {abs(total_arc - 2*math.pi*R) < 0.01}")

# ===== Total chain length =====
total = straight_top + 2*straight_AC_world + total_arc
print(f"\n--- TOTAL CHAIN LENGTH ---")
print(f"  Top straight:    {straight_top:.3f} mm")
print(f"  2x Diagonal:     {2*straight_AC_world:.3f} mm")
print(f"  Total arc:       {total_arc:.3f} mm")
print(f"  TOTAL:           {total:.3f} mm")
print(f"  Links:           {total/p:.2f}")
print(f"  User's value:    532.6 mm -> {532.6/p:.2f} links")

# ===== Simplified formula =====
print(f"\n--- SIMPLIFIED FORMULA ---")
print(f"  Since total_arc = 2*pi*R (constant):")
print(f"  L = a + 2*sqrt((a/2)^2 + h^2) + 2*pi*R")
print(f"  L = {a} + 2*{center_dist_AC:.3f} + {2*math.pi*R:.3f}")
print(f"  L = {a + 2*center_dist_AC + 2*math.pi*R:.3f} mm")
print(f"\n  To find h from L:")
print(f"  h = sqrt(((L - a - 2*pi*R)/2)^2 - (a/2)^2)")

# ===== Recalculate table =====
print(f"\n{'='*90}")
print("CORRECTED TABLE (80-150mm range)")
print("=" * 90)
print(f"{'Links':<6} {'L(mm)':<10} {'h(mm)':<12} {'diag(mm)':<12} {'Verification'}")
print("-" * 65)

arc_const = 2 * math.pi * R
for n in range(33, 50):
    L = n * p
    remainder = L - a - arc_const
    if remainder <= 0:
        continue
    half_diag = remainder / 2
    h_sq = half_diag**2 - half_a**2
    if h_sq <= 0:
        continue
    h_val = math.sqrt(h_sq)
    diag_val = math.sqrt(half_a**2 + h_val**2)
    
    # Verify
    total_check = a + 2*diag_val + arc_const
    err = abs(total_check - L)
    
    marker = ""
    if 80 <= h_val <= 150:
        marker = " <-- in range"
    if 50 <= h_val <= 200:
        print(f"{n:<6} {L:<10.1f} {h_val:<12.3f} {diag_val:<12.3f} err={err:.4f}{marker}")
