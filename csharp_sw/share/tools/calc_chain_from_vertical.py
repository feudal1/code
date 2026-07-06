"""
根据底部链轮的垂直位置(80-150mm)，计算所需的链条节数
两上链轮中心距120mm固定
"""
import math
import json

def calculate_links_for_vertical_positions():
    """
    对于每个垂直距离(80, 92.7, 105.4, ... 150mm)
    计算需要多少节链条才能让底部链轮在该位置
    
    几何关系：
    - 两上链轮水平中心距: 120mm
    - 底部链轮垂直距离: h (从80到150mm，每节12.7mm递增)
    - 链条总长度 = 上边直线段 + 2×斜边 + 包角弧长
    """
    horizontal_center_dist = 120  # 两上链轮水平中心距 (mm)
    pitch = 12.7  # 08B链条节距 (mm)
    
    # 链轮参数
    teeth = 11
    pitch_circle_diameter = pitch / math.sin(math.pi / teeth)
    pitch_circle_radius = pitch_circle_diameter / 2
    
    results = []
    
    print("=" * 100)
    print("根据底部链轮垂直位置计算所需链条节数")
    print("=" * 100)
    print(f"\n参数:")
    print(f"  两上链轮水平中心距: {horizontal_center_dist} mm")
    print(f"  链条节距: {pitch} mm")
    print(f"  链轮齿数: {teeth}")
    print(f"  节圆直径: {pitch_circle_diameter:.2f} mm\n")
    print(f"{'垂直距离(mm)':<12} {'斜边(mm)':<12} {'链条总长(mm)':<14} {'节数':<8} {'实际节数':<8} {'误差(mm)':<10}")
    print("-" * 100)
    
    # 从80mm开始，每次增加12.7mm（一节）
    vertical_dist = 80.0
    step = 0
    
    while vertical_dist <= 150.0:
        # 计算斜边长度（从上链轮到下链轮）
        half_horizontal = horizontal_center_dist / 2
        diagonal = math.sqrt(half_horizontal**2 + vertical_dist**2)
        
        # 计算链条总长度（简化模型）
        # 链条绕过三个链轮，形成三角形
        # 总长 ≈ 上边直线段 + 2×斜边 + 包角修正
        
        # 计算包角（弧度）
        angle_to_bottom = math.atan(vertical_dist / half_horizontal)  # 斜边与水平夹角
        wrap_angle_upper = math.pi - 2 * angle_to_bottom  # 上链轮包角
        wrap_angle_bottom = 2 * angle_to_bottom  # 下链轮包角
        
        # 链条长度 = 直线段 + 弧长
        straight_top = horizontal_center_dist
        straight_sides = 2 * diagonal
        arc_length = (wrap_angle_upper * pitch_circle_radius * 2 + 
                     wrap_angle_bottom * pitch_circle_radius)
        
        total_chain_length = straight_top + straight_sides + arc_length
        
        # 计算需要的节数
        required_links = total_chain_length / pitch
        actual_links = round(required_links)
        length_error = abs(actual_links * pitch - total_chain_length)
        
        result = {
            "step": step,
            "vertical_distance_mm": round(vertical_dist, 2),
            "diagonal_mm": round(diagonal, 3),
            "total_chain_length_mm": round(total_chain_length, 2),
            "required_links": round(required_links, 2),
            "actual_links": actual_links,
            "actual_chain_length_mm": round(actual_links * pitch, 2),
            "error_mm": round(length_error, 3),
            "note": f"第{step}节位置"
        }
        results.append(result)
        
        if step < 6 or vertical_dist >= 145:
            print(f"{vertical_dist:<12.1f} {diagonal:<12.3f} {total_chain_length:<14.2f} "
                  f"{required_links:<8.2f} {actual_links:<8} {length_error:<10.3f}")
        elif step == 6:
            print("...")
        
        vertical_dist += pitch
        step += 1
    
    print("-" * 100)
    print(f"\n共计算 {len(results)} 个位置点")
    
    # 导出JSON
    output = {
        "success": True,
        "message": f"计算完成，共{len(results)}个位置",
        "parameters": {
            "horizontal_center_distance_mm": horizontal_center_dist,
            "pitch_mm": pitch,
            "teeth": teeth,
            "vertical_range": "80-150mm",
            "step_mm": pitch
        },
        "count": len(results),
        "results": results
    }
    
    with open('chain_links_for_vertical_positions.json', 'w', encoding='utf-8') as f:
        json.dump(output, f, indent=2, ensure_ascii=False)
    
    print(f"\n完整结果已保存到: chain_links_for_vertical_positions.json")
    
    return results

if __name__ == "__main__":
    calculate_links_for_vertical_positions()
