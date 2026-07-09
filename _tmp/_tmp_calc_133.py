"""Exact replication of explain_chain_detail.py Newton iteration, with R_eff correction."""
import math

a = 120.0   # upper sprocket center distance (mm)
p = 12.7    # chain pitch (mm)
Z = 14      # teeth

D = p / math.sin(math.pi / Z)
R = D / 2
R_eff = R - p / 2   # effective radius correction

print("3-sprocket Newton model (exact from explain_chain_detail.py)")
print("a={}mm, p={}mm, Z={}".format(a, p, Z))
print("D={:.4f}mm, R={:.4f}mm, R_eff={:.4f}mm".format(D, R, R_eff))
print()
print("{:>6} {:>10} {:>14} {:>14}".format("Links", "L(mm)", "h_R(mm)", "h_Reff(mm)"))
print("-" * 50)

for num_links in range(34, 50):
    chain_length = num_links * p
    
    # With original R
    h_R = 80.0 + (num_links - 33) * p
    for _ in range(100):
        half_a = a / 2
        diag = math.sqrt(half_a**2 + h_R**2)
        theta = math.atan(h_R / half_a)
        arc = 2*(math.pi - 2*theta)*R + 2*theta*R
        calc_len = a + 2*diag + arc
        error = calc_len - chain_length
        if abs(error) < 0.001:
            break
        h_p = h_R + 0.01
        diag_p = math.sqrt(half_a**2 + h_p**2)
        theta_p = math.atan(h_p / half_a)
        arc_p = 2*(math.pi - 2*theta_p)*R + 2*theta_p*R
        calc_len_p = a + 2*diag_p + arc_p
        deriv = (calc_len_p - calc_len) / 0.01
        if abs(deriv) < 1e-10:
            break
        h_new = h_R - error / deriv
        if abs(h_new - h_R) < 0.001:
            h_R = h_new
            break
        h_R = max(10, h_new)
    
    # With R_eff
    h_Reff = 80.0 + (num_links - 33) * p
    for _ in range(100):
        half_a = a / 2
        diag = math.sqrt(half_a**2 + h_Reff**2)
        theta = math.atan(h_Reff / half_a)
        arc = 2*(math.pi - 2*theta)*R_eff + 2*theta*R_eff
        calc_len = a + 2*diag + arc
        error = calc_len - chain_length
        if abs(error) < 0.001:
            break
        h_p = h_Reff + 0.01
        diag_p = math.sqrt(half_a**2 + h_p**2)
        theta_p = math.atan(h_p / half_a)
        arc_p = 2*(math.pi - 2*theta_p)*R_eff + 2*theta_p*R_eff
        calc_len_p = a + 2*diag_p + arc_p
        deriv = (calc_len_p - calc_len) / 0.01
        if abs(deriv) < 1e-10:
            break
        h_new = h_Reff - error / deriv
        if abs(h_new - h_Reff) < 0.001:
            h_Reff = h_new
            break
        h_Reff = max(10, h_new)
    
    if 80 <= h_R <= 160:
        print("{:>6} {:>10.1f} {:>14.3f} {:>14.3f}".format(num_links, chain_length, h_R, h_Reff))

print()
print("39 links: h_R={:.3f}mm, h_Reff={:.3f}mm".format(0, 0))  # placeholder
