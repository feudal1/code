import math
import json
import random

def rotate_point(point, angle, center=(0, 0)):
    x, y = point
    cx, cy = center
    x -= cx
    y -= cy
    rad = math.radians(angle)
    cos_rad, sin_rad = math.cos(rad), math.sin(rad)
    new_x = x * cos_rad - y * sin_rad
    new_y = x * sin_rad + y * cos_rad
    new_x += cx
    new_y += cy
    return (new_x, new_y)

def get_bounding_box_area(points, angle):
    rotated_points = [rotate_point(p, -angle) for p in points]
    x_coords = [p[0] for p in rotated_points]
    y_coords = [p[1] for p in rotated_points]
    min_x, max_x = min(x_coords), max(x_coords)
    min_y, max_y = min(y_coords), max(y_coords)
    width = max_x - min_x
    height = max_y - min_y
    area = width * height
    return area, (min_x, max_x, min_y, max_y)

def ternary_search_min_area(points, left, right, eps=1e-6):
    while right - left > eps:
        mid1 = left + (right - left) / 3
        mid2 = right - (right - left) / 3
        area1, _ = get_bounding_box_area(points, mid1)
        area2, _ = get_bounding_box_area(points, mid2)
        if area1 < area2:
            right = mid2
        else:
            left = mid1
    optimal_angle = (left + right) / 2
    min_area, bounds = get_bounding_box_area(points, optimal_angle)
    return optimal_angle, min_area, bounds

def get_oriented_bounding_box_approx(points):
    if len(points) < 2:
        return None
    angles_to_check = []
    for i in range(0, 180, 2):
        angles_to_check.append(i)
    max_dist = 0
    farthest_pair = None
    for i in range(len(points)):
        for j in range(i+1, len(points)):
            dist = math.sqrt((points[i][0]-points[j][0])**2 + (points[i][1]-points[j][1])**2)
            if dist > max_dist:
                max_dist = dist
                farthest_pair = (points[i], points[j])
    if farthest_pair:
        p1, p2 = farthest_pair
        angle = math.degrees(math.atan2(p2[1] - p1[1], p2[0] - p1[0]))
        angles_to_check.extend([angle, angle + 90])
    angles_to_check = list(set([a % 180 for a in angles_to_check]))
    min_area = float('inf')
    best_angle = 0
    best_bounds = None
    for angle in angles_to_check:
        area, bounds = get_bounding_box_area(points, angle)
        if area < min_area:
            min_area = area
            best_angle = angle
            best_bounds = bounds
    search_range = 5
    left_angle = (best_angle - search_range) % 180
    right_angle = (best_angle + search_range) % 180
    if left_angle > right_angle:
        optimal_angle1, min_area1, bounds1 = ternary_search_min_area(points, 0, right_angle)
        optimal_angle2, min_area2, bounds2 = ternary_search_min_area(points, left_angle, 180)
        if min_area1 < min_area2:
            optimal_angle = optimal_angle1
            min_area = min_area1
            best_bounds = bounds1
        else:
            optimal_angle = optimal_angle2
            min_area = min_area2
            best_bounds = bounds2
    else:
        optimal_angle, min_area, best_bounds = ternary_search_min_area(points, left_angle, right_angle)
    min_x, max_x, min_y, max_y = best_bounds
    width = max_x - min_x
    height = max_y - min_y
    rotated_corners = [
        (min_x, min_y),
        (max_x, min_y),
        (max_x, max_y),
        (min_x, max_y)
    ]
    corners = [rotate_point(p, optimal_angle) for p in rotated_corners]
    center_x = (min_x + max_x) / 2
    center_y = (min_y + max_y) / 2
    center_original = rotate_point((center_x, center_y), optimal_angle)
    return {
        'type': 'OBB',
        'corners': corners,
        'width': width,
        'height': height,
        'area': min_area,
        'angle': optimal_angle,
        'center': center_original
    }

random.seed(42)
cases = []
for ci in range(200):
    n = random.randint(3, 40)
    pts = []
    for _ in range(n):
        pts.append((random.uniform(-1000, 1000), random.uniform(-1000, 1000)))
    # 去重（Python set 语义）
    unique = list(set(pts))
    r = get_oriented_bounding_box_approx(unique)
    cases.append({
        'points': unique,
        'obb': r
    })

out = []
for c in cases:
    r = c['obb']
    out.append({
        'corners': r['corners'],
        'width': r['width'],
        'height': r['height'],
        'area': r['area'],
        'angle': r['angle'],
        'center': r['center'],
    })

with open(r'E:\code\code\_tmp_scripts\obb_parity_python.json', 'w') as f:
    json.dump({'points_all': [c['points'] for c in cases], 'results': out}, f, indent=1)
print('cases:', len(cases))
print('sample:', json.dumps(out[0], indent=1))
