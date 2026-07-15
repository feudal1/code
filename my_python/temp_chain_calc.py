import math

# Parameters
a = 82.0  # horizontal center distance (mm)
p = 12.7  # chain pitch (mm), 08B
Z = 14    # teeth count

# Calculate pitch circle diameter and radius
D = p / math.sin(math.pi / Z)
R = D / 2.0
half_a = a / 2.0

print("=== Chain Transmission Calculation ===")
print(f"Horizontal center distance a = {a} mm")
print(f"Chain pitch p = {p} mm (08B)")
print(f"Sprocket teeth Z = {Z}")
print(f"Pitch circle diameter D = p/sin(pi/Z) = {D:.4f} mm")
print(f"Pitch circle radius R = {R:.4f} mm")
print(f"2*pi*R = {2*math.pi*R:.4f} mm")
print()

print(f"{'Links':<6} {'L(mm)':<12} {'h(mm)':<16} {'Diag(mm)':<12} {'Alpha(deg)':<12} {'Iter':<10}")
print("-" * 70)

results = []

for links in range(49, 54):
    L = links * p  # chain total length
    
    # Initial guess
    h_guess = (L - a - 2*math.pi*R) / 2.0
    if h_guess < 50.0:
        h_guess = 50.0
    
    iterations = 0
    for _ in range(100):
        diag = math.sqrt(half_a**2 + h_guess**2)
        alpha = math.atan(h_guess / half_a)
        
        straight_top = a
        straight_sides = 2 * diag
        arc_length = (math.pi - 2*alpha) * R * 2 + 2*alpha * R
        
        calc_L = straight_top + straight_sides + arc_length
        error = calc_L - L
        
        iterations += 1
        if abs(error) < 0.001:
            break
        
        h_guess = h_guess * (L / calc_L)
    
    diag_final = math.sqrt(half_a**2 + h_guess**2)
    alpha_final = math.degrees(math.atan(h_guess / half_a))
    
    results.append((links, L, h_guess, diag_final, alpha_final, iterations))
    print(f"{links:<6} {L:<12.1f} {h_guess:<16.3f} {diag_final:<12.3f} {alpha_final:<12.3f} {iterations:<10}")

print()
print("=== Summary ===")
for r in results:
    links, L, h = r[0], r[1], r[2]
    print(f"  {links} links -> L={L:.1f}mm -> h={h:.1f}mm")
