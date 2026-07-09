"""
根据底部链轮的垂直位置(80-150mm)，计算所需的链条节数
两上链轮中心距120mm固定

弦长模型：弧长 = Z*p（常量）
公式: L = a + 2*sqrt((a/2)^2 + h^2) + Z*p
"""
import math
import json

def calculate_links_for_vertical_positions():
    """
    对于每个垂直距离(80, 92.7, 105.4, ... 150mm)
    计算需要多少节链条才能让底部链轮在该位置
    
    弦长模型：
    - 两上链轮水平中心距: 120mm
    - 底部链轮垂直距离: h
    - 弧长 = Z*p（常量，三链轮总包角=360°）
    - L = a + 2*sqrt((a/2)^2 + h^2) + Z*p
    """
    horizontal_center_dist = 120  # 两上链轮水平中心距 (mm)
    pitch = 12.7  # 08B链条节距 (mm)
    
    # 链轮参数
    teeth = 11
    pitch_circle_diameter = pitch / math.sin(math.pi / teeth)
    pitch_circle_radius = pitch_circle_diameter / 2
    
    # 弦长模型：弧长 = Z*p（常量）
    arc_length_const = teeth * pitch  # 11 * 12.7 = 139.7mm
    
    results = []
    
    print("=" * 100)
    print("根据底部链轮垂直位置计算所需链条节数（弦长模型）")
    print("=" * 100)
    print(f"\n参数:")
    print(f"  两上链轮水平中心距: {horizontal_center_dist} mm")
    print(f"  链条节距: {pitch} mm")
    print(f"  链轮齿数: {teeth}")
    print(f"  节圆直径: {pitch_circle_diameter:.2f} mm")
    print(f"  弧长(常量): Z*p = {teeth}*{pitch} = {arc_length_const:.1f} mm\n")
    print(f"{'h(mm)':<10} {'2x斜边':<12} {'弧长':<10} {'链条总长':<14} {'计算节数':<10} {'实际节数':<8}")
    print("-" * 80)
    
    # 从80mm开始，每次增加12.7mm（一节）
    vertical_dist = 80.0
    step = 0
    
    while vertical_dist <= 150.0:
        half_a = horizontal_center_dist / 2
        diagonal = math.sqrt(half_a**2 + vertical_dist**2)
        
        # 弦长模型: L = a + 2*diag + Z*p
        total_chain_length = horizontal_center_dist + 2 * diagonal + arc_length_const
        
        # 计算需要的节数
        required_links = total_chain_length / pitch
        actual_links = round(required_links)
        length_error = abs(actual_links * pitch - total_chain_length)
        
        result = {
            "step": step,
            "vertical_distance_mm": round(vertical_dist, 2),
            "diagonal_mm": round(diagonal, 3),
            "arc_length_mm": round(arc_length_const, 2),
            "total_chain_length_mm": round(total_chain_length, 2),
            "required_links": round(required_links, 2),
            "actual_links": actual_links,
            "actual_chain_length_mm": round(actual_links * pitch, 2),
            "error_mm": round(length_error, 3),
            "note": f"第{step}节位置"
        }
        results.append(result)
        
        if step < 6 or vertical_dist >= 145:
            print(f"{vertical_dist:<10.1f} {2*diagonal:<12.1f} {arc_length_const:<10.1f} "
                  f"{total_chain_length:<14.2f} {required_links:<10.2f} {actual_links:<8}")
        elif step == 6:
            print("...")
        
        vertical_dist += pitch
        step += 1
    
    print("-" * 80)
    print(f"\n共计算 {len(results)} 个位置点")
    
    # 导出JSON
    output = {
        "success": True,
        "message": f"计算完成（弦长模型），共{len(results)}个位置",
        "parameters": {
            "horizontal_center_distance_mm": horizontal_center_dist,
            "pitch_mm": pitch,
            "teeth": teeth,
            "arc_length_const_mm": round(arc_length_const, 2),
            "vertical_range": "80-150mm",
            "step_mm": pitch,
            "model": "L = a + 2*diag + Z*p"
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
