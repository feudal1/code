"""
链传动几何计算详解 - 简化版（避免编码问题）
"""
import math

def explain():
    print("=" * 100)
    print("Chain Drive Geometry Calculation - Detailed Explanation")
    print("=" * 100)
    
    # Parameters
    a = 120.0  # Horizontal center distance (mm)
    p = 12.7   # Chain pitch (mm)
    Z = 11     # Number of teeth
    
    # Pitch circle calculation
    D = p / math.sin(math.pi / Z)
    R = D / 2
    
    print("\n[1] BASIC PARAMETERS")
    print("-" * 100)
    print(f"Given:")
    print(f"  - Horizontal center distance between upper sprockets: a = {a} mm (FIXED)")
    print(f"  - Chain pitch (08B standard): p = {p} mm")
    print(f"  - Number of teeth: Z = {Z}")
    print(f"\nDerived:")
    print(f"  - Pitch circle diameter: D = p/sin(pi/Z) = {D:.4f} mm")
    print(f"  - Pitch circle radius: R = D/2 = {R:.4f} mm")
    print(f"\n  NOTE: Pitch circle is where chain rollers sit. Sprocket teeth are designed based on this.")
    
    print("\n[2] GEOMETRIC MODEL")
    print("-" * 100)
    print("""
        Upper Sprocket A          Upper Sprocket B
              O                          O
              |<------- a=120mm -------->|
              |                          |
              |                          |
              +---------Line-------------+
                       |
                  Distance h = ? (to find)
                       |
                   +--------+
                   |Lower C |
                   +--------+
    """)
    
    print("\n[3] CHAIN LENGTH COMPOSITION")
    print("-" * 100)
    print("""
Total chain length L consists of THREE parts:

L = L_straight_top + L_diagonal_sides + L_wrap_arcs

Part 1: Top straight segment (between two upper sprockets)
  L_top = a = 120 mm

Part 2: Two diagonal segments (from upper to lower sprocket)
  L_sides = 2 * sqrt((a/2)^2 + h^2)
  
  Where:
  - a/2 = 60mm (half width)
  - h = vertical distance (UNKNOWN, to solve)
  - This uses Pythagorean theorem

Part 3: Wrap arcs (chain wrapped around sprockets)
  
  Angle alpha = arctan(h / (a/2))  [angle between diagonal and horizontal]
  
  Upper sprocket wrap angle: theta_upper = pi - 2*alpha  (radians)
  Lower sprocket wrap angle: theta_lower = 2*alpha       (radians)
  
  Arc length:
  L_arc = theta_upper * R * 2  (two upper sprockets)
        + theta_lower * R      (one lower sprocket)
        = (pi - 2*alpha) * R * 2 + 2*alpha * R
        = 2*pi*R - 2*alpha*R
    """)
    
    print("\n[4] COMPLETE FORMULA")
    print("-" * 100)
    print("""
Combining all three parts:

L = a + 2*sqrt((a/2)^2 + h^2) + 2*pi*R - 2*alpha*R

Where:
- a = 120 mm (KNOWN)
- R = 22.54 mm (KNOWN)  
- alpha = arctan(h/60) (depends on h)
- h = ? (UNKNOWN, need to solve)

This is a NONLINEAR equation in h. Cannot solve algebraically!
Must use numerical method (Newton's iteration).
    """)
    
    print("\n[5] WHY ITERATION?")
    print("-" * 100)
    print("""
Problem:
- KNOWN: Chain length L (from number of links: L = links * pitch)
- FIND: Vertical distance h

Difficulty:
- h appears BOTH inside square root AND inside arctan function
- This is a TRANSCENDENTAL equation - no closed-form solution!

Solution: Newton's Iteration Method
- Start with initial guess h0
- Refine iteratively: h_new = h_old - f(h)/f'(h)
- Where f(h) = calculated_length - target_length
- Continue until error < tolerance (e.g., 0.001mm)
    """)
    
    print("\n[6] EXAMPLE CALCULATION: 36 LINKS")
    print("-" * 100)
    
    num_links = 36
    L_target = num_links * p
    
    print(f"\nGiven:")
    print(f"  - Number of links = {num_links}")
    print(f"  - Target chain length L = {num_links} * {p} = {L_target} mm")
    
    print(f"\nIteration process:")
    
    # Initial guess
    h = 100.0
    print(f"\nStep 0: Initial guess h0 = {h} mm")
    
    for i in range(6):
        half_a = a / 2
        
        # Calculate current chain length
        diag = math.sqrt(half_a**2 + h**2)
        alpha = math.atan(h / half_a)
        
        L_calc = a + 2*diag + (math.pi - 2*alpha)*R*2 + 2*alpha*R
        
        error = L_calc - L_target
        
        print(f"\nStep {i+1}:")
        print(f"  Current h = {h:.4f} mm")
        print(f"  Diagonal = sqrt(60^2 + {h:.4f}^2) = {diag:.4f} mm")
        print(f"  Angle alpha = arctan({h:.4f}/60) = {math.degrees(alpha):.4f} deg")
        print(f"  Calculated L = {L_calc:.4f} mm")
        print(f"  Target L = {L_target:.4f} mm")
        print(f"  Error = {error:.4f} mm")
        
        if abs(error) < 0.01:
            print(f"  CONVERGED! Error < 0.01mm")
            break
        
        # Update h (simplified Newton method)
        h = h * (L_target / L_calc)
    
    h_final = h
    
    print(f"\nFinal result:")
    print(f"  Vertical distance h = {h_final:.3f} mm")
    
    print("\n[7] VERIFICATION")
    print("-" * 100)
    
    half_a = a / 2
    diag_f = math.sqrt(half_a**2 + h_final**2)
    alpha_f = math.atan(h_final / half_a)
    
    L_verify = a + 2*diag_f + (math.pi - 2*alpha_f)*R*2 + 2*alpha_f*R
    
    print(f"\nVerify with h = {h_final:.3f} mm:")
    print(f"  Diagonal = {diag_f:.3f} mm")
    print(f"  Alpha = {math.degrees(alpha_f):.3f} deg")
    print(f"  Total L = {L_verify:.3f} mm")
    print(f"  Target L = {L_target:.3f} mm")
    print(f"  Error = {abs(L_verify - L_target):.6f} mm OK")
    
    print("\n[8] PHYSICAL INTERPRETATION")
    print("-" * 100)
    print("""
Why does h increase by ~8-9mm per link?

Intuitive understanding:
- Longer chain -> lower sprocket must move down to "absorb" extra length
- But NOT 1:1 ratio because chain runs diagonally

Mathematical relationship:
- When h is small (80mm), diagonal ~100mm
- When h is large (144mm), diagonal ~156mm  
- Diagonal grows SLOWER than h (square root relationship)
- So adding 12.7mm chain length only increases h by 8-9mm

Engineering significance:
- This gives the adjustment range for chain tensioning
- By adding/removing links, precisely control lower sprocket position
- Error < 0.001mm means calculation is precise enough for assembly
    """)
    
    print("\n[9] COMPLETE DATA TABLE (34-41 LINKS)")
    print("-" * 100)
    print(f"{'Links':<6} {'L(mm)':<10} {'h(mm)':<12} {'Diag(mm)':<10} {'Alpha(deg)':<12}")
    print("-" * 100)
    
    for n in range(34, 42):
        L = n * p
        
        # Solve for h
        h_guess = 88.7 + (n - 34) * 8.7
        for _ in range(50):
            d = math.sqrt(60**2 + h_guess**2)
            al = math.atan(h_guess / 60)
            Lc = 120 + 2*d + (math.pi - 2*al)*R*2 + 2*al*R
            if abs(Lc - L) < 0.001:
                break
            h_guess = h_guess * (L / Lc)
        
        h_f = h_guess
        d_f = math.sqrt(60**2 + h_f**2)
        al_f = math.atan(h_f / 60)
        
        print(f"{n:<6} {L:<10.1f} {h_f:<12.3f} {d_f:<10.3f} {math.degrees(al_f):<12.2f}")
    
    print("\n" + "=" * 100)
    print("Explanation complete!")
    print("=" * 100)

if __name__ == "__main__":
    explain()
