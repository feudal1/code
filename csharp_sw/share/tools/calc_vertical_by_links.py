"""
根据链条节数计算底部链轮的垂直位置
从80mm开始，按每节12.7mm叠加链条长度，计算对应的垂直距离
"""
import math
import json

def calculate_vertical_from_links():
    """
    已知：
    - 两上链轮水平中心距: 120mm (固定)
    - 链条节距: 12.7mm
    - 链条节数: 从某个起始值开始递增
    
    求：底部链轮到两上链轮中心连线的垂直距离
    
    几何关系：
    链条总长 = 上边直线段 + 2×斜边 + 包角弧长
    L = a + 2*sqrt((a/2)^2 + h^2) + arc_length
    
    需要迭代求解 h
    """
    horizontal_center_dist = 120  # 两上链轮水平中心距 (mm)
    pitch = 12.7  # 08B链条节距 (mm)
    
    # 链轮参数
    teeth = 11
    pitch_circle_diameter = pitch / math.sin(math.pi / teeth)
    pitch_circle_radius = pitch_circle_diameter / 2
    
    results = []
    
    print("=" * 110)
    print("根据链条节数计算底部链轮垂直位置")
    print("=" * 110)
    print(f"\n参数:")
    print(f"  两上链轮水平中心距: {horizontal_center_dist} mm")
    print(f"  链条节距: {pitch} mm")
    print(f"  链轮齿数: {teeth}")
    print(f"  节圆直径: {pitch_circle_diameter:.2f} mm\n")
    print(f"{'节数':<6} {'链条总长(mm)':<14} {'垂直距离(mm)':<15} {'斜边(mm)':<12} {'误差(mm)':<10} {'备注'}")
    print("-" * 110)
    
    # 从33节开始（对应约80mm垂直距离），到41节（对应约143mm）
    for num_links in range(33, 42):
        chain_length = num_links * pitch
        
        # 初始猜测垂直距离
        h_guess = 80.0 + (num_links - 33) * pitch
        
        # 牛顿迭代法求解垂直距离 h
        for iteration in range(100):
            half_horizontal = horizontal_center_dist / 2
            
            # 斜边
            diagonal = math.sqrt(half_horizontal**2 + h_guess**2)
            
            # 包角计算
            angle_to_bottom = math.atan(h_guess / half_horizontal)
            wrap_angle_upper = math.pi - 2 * angle_to_bottom
            wrap_angle_bottom = 2 * angle_to_bottom
            
            # 链条长度
            straight_top = horizontal_center_dist
            straight_sides = 2 * diagonal
            arc_length = wrap_angle_upper * pitch_circle_radius * 2 + wrap_angle_bottom * pitch_circle_radius
            
            calculated_length = straight_top + straight_sides + arc_length
            
            # 误差
            error = calculated_length - chain_length
            
            if abs(error) < 0.001:
                break
            
            # 数值微分求导数
            h_plus = h_guess + 0.01
            diagonal_plus = math.sqrt(half_horizontal**2 + h_plus**2)
            angle_plus = math.atan(h_plus / half_horizontal)
            wrap_upper_plus = math.pi - 2 * angle_plus
            wrap_bottom_plus = 2 * angle_plus
            arc_plus = wrap_upper_plus * pitch_circle_radius * 2 + wrap_bottom_plus * pitch_circle_radius
            calc_len_plus = straight_top + 2 * diagonal_plus + arc_plus
            
            derivative = (calc_len_plus - calculated_length) / 0.01
            
            if abs(derivative) < 1e-10:
                break
            
            h_new = h_guess - error / derivative
            
            if abs(h_new - h_guess) < 0.001:
                break
            
            h_guess = max(10, h_new)  # 保证h为正
        
        vertical_distance = h_guess
        
        # 验证
        diagonal_final = math.sqrt(half_horizontal**2 + vertical_distance**2)
        angle_final = math.atan(vertical_distance / half_horizontal)
        wrap_upper_final = math.pi - 2 * angle_final
        wrap_bottom_final = 2 * angle_final
        arc_final = wrap_upper_final * pitch_circle_radius * 2 + wrap_bottom_final * pitch_circle_radius
        final_length = straight_top + 2 * diagonal_final + arc_final
        final_error = abs(final_length - chain_length)
        
        result = {
            "chain_links": num_links,
            "chain_length_mm": round(chain_length, 2),
            "vertical_distance_mm": round(vertical_distance, 3),
            "diagonal_mm": round(diagonal_final, 3),
            "calculated_length_mm": round(final_length, 2),
            "error_mm": round(final_error, 3),
            "note": f"{num_links}节链条"
        }
        results.append(result)
        
        status = "✓" if final_error < 0.1 else "⚠"
        note_text = f"第{num_links-32}个位置" if 80 <= vertical_distance <= 150 else "超出范围"
        print(f"{num_links:<6} {chain_length:<14.1f} {vertical_distance:<15.3f} {diagonal_final:<12.3f} "
              f"{final_error:<10.3f} {note_text}")
    
    print("-" * 110)
    print(f"\n共计算 {len(results)} 种节数配置")
    
    # 过滤出80-150mm范围内的结果
    valid_results = [r for r in results if 80 <= r['vertical_distance_mm'] <= 150]
    
    output = {
        "success": True,
        "message": f"计算完成",
        "parameters": {
            "horizontal_center_distance_mm": horizontal_center_dist,
            "pitch_mm": pitch,
            "teeth": teeth,
            "pitch_circle_diameter_mm": round(pitch_circle_diameter, 2)
        },
        "total_configurations": len(results),
        "valid_configurations_80_150mm": len(valid_results),
        "results": valid_results
    }
    
    with open('chain_vertical_by_links.json', 'w', encoding='utf-8') as f:
        json.dump(output, f, indent=2, ensure_ascii=False)
    
    print(f"\n有效结果(80-150mm范围)已保存到: chain_vertical_by_links.json")
    print(f"共 {len(valid_results)} 个有效配置")
    
    return valid_results

if __name__ == "__main__":
    calculate_vertical_from_links()
