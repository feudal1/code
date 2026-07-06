"""
Chain Drive Geometry Calculation - Detailed Explanation
Why we calculate this way, step by step
"""
import math

def explain():
    print("=" * 100)
    print("CHAIN DRIVE GEOMETRY - DETAILED EXPLANATION")
    print("=" * 100)

    # ========== 1. Physical Setup ==========
    print("\n[1] PHYSICAL SETUP")
    print("-" * 100)
    print("""
    Three identical sprockets arranged in a triangle:
    
        Upper-Left(A)           Upper-Right(B)
            O-------- 120mm --------O
             \\                     /
              \\                   /
               \\                 /
                \\               /
                 \\             /
                  \\           /
                   \\         /
                    \\       /
                     \\     /
                      \\   /
                       \\ /
                    O Bottom(C)
                    (centered below A-B)
    
    GIVEN:
      - Horizontal distance A-to-B: a = 120mm (FIXED)
      - Chain pitch (08B): p = 12.7mm
      - All sprockets: Z = 11 teeth
      - Bottom sprocket C is centered horizontally between A and B
      - C can move up/down vertically
    
    FIND: For each integer chain link count, what is the vertical distance h?
    """)

    # ========== 2. Pitch Circle ==========
    print("\n[2] PITCH CIRCLE DIAMETER")
    print("-" * 100)
    
    a = 120.0
    p = 12.7
    Z = 11
    D = p / math.sin(math.pi / Z)
    R = D / 2

    print(f"""
    The pitch circle is where chain rollers sit.
    
    For a sprocket with Z teeth and chain pitch P:
      D = P / sin(pi/Z)
      
    Why? Each tooth spans angle 2*pi/Z. Half of that is pi/Z.
    In the right triangle: sin(pi/Z) = (P/2) / R
    So: R = P / (2*sin(pi/Z)), D = 2R = P / sin(pi/Z)
    
    D = {p} / sin(pi/{Z}) = {p} / {math.sin(math.pi/Z):.6f} = {D:.4f} mm
    R = {R:.4f} mm
    """)

    # ========== 3. Chain Path Breakdown ==========
    print("\n[3] CHAIN PATH - 4 SEGMENTS")
    print("-" * 100)
    print(f"""
    The chain wraps around all 3 sprockets. Total length = sum of 4 parts:
    
    PART 1: Top straight (A to B along the top)
            Length = a = {a} mm
            
    PART 2: Left diagonal (A down to C)
            Length = sqrt((a/2)^2 + h^2)  [Pythagorean theorem]
            Because: horizontal = a/2 = {a/2}mm, vertical = h
            
    PART 3: Right diagonal (C up to B)  
            Length = sqrt((a/2)^2 + h^2)  [same as left, by symmetry]
            
    PART 4: Arc lengths around sprockets
            Chain wraps around part of each sprocket's pitch circle.
    
    So: L = a + 2*sqrt((a/2)^2 + h^2) + arc_total
    """)

    # ========== 4. Wrap Angles ==========
    print("\n[4] WRAP ANGLES - Why pi - 2*theta?")
    print("-" * 100)

    h_ex = 100.0
    half_a = a / 2
    theta = math.atan(h_ex / half_a)
    theta_deg = math.degrees(theta)

    print(f"""
    Let theta = angle of the diagonal from horizontal
    
    Using h = {h_ex}mm as example:
    
    At sprocket A, the diagonal goes down at angle theta:
      tan(theta) = h / (a/2) = {h_ex} / {half_a} = {h_ex/half_a:.4f}
      theta = {theta_deg:.2f} degrees
    
    WRAP ANGLE DERIVATION:
    
    At each upper sprocket (A or B):
    - Chain comes in horizontally from the other upper sprocket
    - Chain leaves diagonally downward at angle theta
    - The chain bends by angle theta at the sprocket
    - Chain wraps around the OUTER side (away from triangle)
    - Wrap angle = pi - 2*theta
    
    Why pi - 2*theta?
    - If theta = 0 (C very close to A-B line): wrap = pi (half circle)
    - If theta increases: wrap decreases (chain bends more, wraps less)
    - The factor of 2 comes from: one theta for the incoming bend,
      one theta for the outgoing bend
    
    At the bottom sprocket (C):
    - Chain comes in from upper-left at angle theta from vertical
    - Chain leaves going upper-right at angle theta from vertical  
    - Chain wraps around the BOTTOM of C
    - Wrap angle = 2*theta
    
    Why 2*theta?
    - Each diagonal makes angle theta with the vertical at C
    - The chain wraps from one side to the other, total = 2*theta
    
    For h = {h_ex}mm:
      theta = {theta_deg:.2f} deg = {theta:.4f} rad
      wrap_upper = pi - 2*{theta:.4f} = {math.pi - 2*theta:.4f} rad = {math.degrees(math.pi - 2*theta):.2f} deg
      wrap_bottom = 2*{theta:.4f} = {2*theta:.4f} rad = {math.degrees(2*theta):.2f} deg
    
    Total arc length:
      arc = 2 * wrap_upper * R + wrap_bottom * R
          = 2 * ({math.pi - 2*theta:.4f}) * {R:.3f} + ({2*theta:.4f}) * {R:.3f}
          = {2*(math.pi-2*theta)*R:.3f} + {2*theta*R:.3f}
          = {2*(math.pi-2*theta)*R + 2*theta*R:.3f} mm
    """)

    # ========== 5. Why Newton's Method ==========
    print("\n[5] WHY NEWTON'S METHOD?")
    print("-" * 100)
    print("""
    The full equation is:
      L = a + 2*sqrt((a/2)^2 + h^2) + R*(2*(pi - 2*atan(h/(a/2))) + 2*atan(h/(a/2)))
      L = a + 2*sqrt((a/2)^2 + h^2) + R*(2*pi - 2*atan(h/(a/2)))
    
    Given L (from chain link count), we need to find h.
    
    This CANNOT be solved algebraically because h appears inside both
    sqrt() and atan() - these are transcendental functions.
    
    So we use Newton's method:
    1. Guess h
    2. Calculate L(h)
    3. Compare with target L
    4. Adjust h using the derivative dL/dh
    5. Repeat until error < 0.001mm
    """)

    # ========== 6. Show each result with full detail ==========
    print("\n[6] CALCULATION FOR EACH LINK COUNT")
    print("-" * 100)

    for num_links in range(34, 42):
        chain_length = num_links * p

        # Newton's method
        h = 80.0 + (num_links - 33) * p
        for _ in range(100):
            half_a = a / 2
            diag = math.sqrt(half_a**2 + h**2)
            theta = math.atan(h / half_a)
            arc = 2*(math.pi - 2*theta)*R + 2*theta*R
            calc_len = a + 2*diag + arc
            error = calc_len - chain_length
            if abs(error) < 0.001:
                break
            h_p = h + 0.01
            diag_p = math.sqrt(half_a**2 + h_p**2)
            theta_p = math.atan(h_p / half_a)
            arc_p = 2*(math.pi - 2*theta_p)*R + 2*theta_p*R
            calc_len_p = a + 2*diag_p + arc_p
            deriv = (calc_len_p - calc_len) / 0.01
            if abs(deriv) < 1e-10:
                break
            h_new = h - error / deriv
            if abs(h_new - h) < 0.001:
                h = h_new
                break
            h = max(10, h_new)

        half_a = a / 2
        diag = math.sqrt(half_a**2 + h**2)
        theta = math.atan(h / half_a)
        wrap_u = math.pi - 2*theta
        wrap_b = 2*theta
        arc_u_total = 2 * wrap_u * R
        arc_b_total = wrap_b * R
        arc_total = arc_u_total + arc_b_total
        total = a + 2*diag + arc_total

        print(f"""
  === {num_links} LINKS ===
  Chain length L = {num_links} x {p} = {chain_length:.1f} mm
  
  Solving for h (vertical distance):
    h = {h:.3f} mm
  
  Verification:
    theta = atan({h:.3f} / {half_a:.1f}) = {math.degrees(theta):.2f} deg
    diagonal = sqrt({half_a:.1f}^2 + {h:.3f}^2) = {diag:.3f} mm
  
    Top straight     = {a:.1f} mm
    2 x diagonal     = 2 x {diag:.3f} = {2*diag:.3f} mm
    Arc (2 x upper)  = 2 x {wrap_u:.4f} rad x {R:.3f} mm = {arc_u_total:.3f} mm
    Arc (bottom)     = {wrap_b:.4f} rad x {R:.3f} mm = {arc_b_total:.3f} mm
    Total arc        = {arc_total:.3f} mm
  
    TOTAL chain      = {a:.1f} + {2*diag:.3f} + {arc_total:.3f} = {total:.3f} mm
    Target           = {chain_length:.1f} mm
    Error            = {abs(total - chain_length):.4f} mm
  
  >> Bottom sprocket vertical distance = {h:.3f} mm
""")

    # ========== 7. Summary Table ==========
    print("\n[7] SUMMARY TABLE")
    print("-" * 100)
    print(f"{'Links':<6} {'Length(mm)':<12} {'h(mm)':<12} {'Diagonal(mm)':<14} {'Arc(mm)':<10}")
    print("-" * 100)
    
    for num_links in range(34, 42):
        chain_length = num_links * p
        h = 80.0 + (num_links - 33) * p
        for _ in range(100):
            half_a = a / 2
            diag = math.sqrt(half_a**2 + h**2)
            theta = math.atan(h / half_a)
            arc = 2*(math.pi - 2*theta)*R + 2*theta*R
            calc_len = a + 2*diag + arc
            error = calc_len - chain_length
            if abs(error) < 0.001:
                break
            h_p = h + 0.01
            diag_p = math.sqrt(half_a**2 + h_p**2)
            theta_p = math.atan(h_p / half_a)
            arc_p = 2*(math.pi - 2*theta_p)*R + 2*theta_p*R
            deriv = (a + 2*diag_p + arc_p - calc_len) / 0.01
            if abs(deriv) < 1e-10:
                break
            h_new = h - error / deriv
            if abs(h_new - h) < 0.001:
                h = h_new
                break
            h = max(10, h_new)
        
        half_a = a / 2
        diag = math.sqrt(half_a**2 + h**2)
        theta = math.atan(h / half_a)
        arc = 2*(math.pi - 2*theta)*R + 2*theta*R
        print(f"{num_links:<6} {chain_length:<12.1f} {h:<12.3f} {diag:<14.3f} {arc:<10.3f}")

    print("\n" + "=" * 100)
    print("KEY INSIGHT: Each additional link (12.7mm) increases h by ~8-9mm")
    print("(not 12.7mm, because some of the extra length goes into the arc)")
    print("=" * 100)

if __name__ == "__main__":
    explain()
