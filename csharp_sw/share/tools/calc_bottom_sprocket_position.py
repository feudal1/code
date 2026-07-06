"""
计算底部链轮到两上部链轮中心连线的垂直距离
按每节链条（12.7mm）叠加，从80mm到150mm
"""
import math
import json

def calculate_bottom_sprocket_positions():
    """
    计算底部链轮在不同水平位置时，到两上链轮中心连线的垂直距离
    """
    center_distance = 120  # 两上链轮中心距 (mm)
    pitch = 12.7  # 08B链条节距 (mm)
    start_dist = 80  # 起始水平距离 (mm)
    end_dist = 150  # 结束水平距离 (mm)
    
    results = []
    current_dist = start_dist
    step_num = 0
    
    print("=" * 80)
    print("底部链轮到两上链轮中心连线的垂直距离计算")
    print("=" * 80)
    print(f"\n参数:")
    print(f"  两上链轮中心距: {center_distance} mm")
    print(f"  链条节距: {pitch} mm")
    print(f"  计算范围: {start_dist} - {end_dist} mm")
    print(f"  叠加方式: 每节{pitch}mm\n")
    
    while current_dist <= end_dist:
        # 计算角度
        angle_rad = math.atan(center_distance / current_dist)
        angle_deg = angle_rad * 180.0 / math.pi
        
        # 计算垂直距离
        vertical_dist = center_distance * math.sin(angle_rad)
        
        result = {
            "step": step_num,
            "horizontal_distance_mm": round(current_dist, 2),
            "vertical_distance_mm": round(vertical_dist, 3),
            "angle_degrees": round(angle_deg, 2),
            "note": f"第{step_num}节，水平距离{current_dist:.1f}mm"
        }
        results.append(result)
        
        if step_num < 10 or current_dist >= end_dist - pitch:
            print(f"第{step_num:<3}节 | 水平: {current_dist:<7.1f}mm | 垂直: {vertical_dist:<8.3f}mm | 角度: {angle_deg:<6.2f}°")
        elif step_num == 10:
            print("...")
        
        current_dist += pitch
        step_num += 1
    
    print("\n" + "=" * 80)
    print(f"共计算 {len(results)} 个位置点")
    print("=" * 80)
    
    # 导出JSON
    output = {
        "success": True,
        "message": f"计算完成，共{len(results)}个位置点",
        "parameters": {
            "center_distance_mm": center_distance,
            "pitch_mm": pitch,
            "range_start_mm": start_dist,
            "range_end_mm": end_dist
        },
        "count": len(results),
        "results": results
    }
    
    # 保存到文件
    with open('bottom_sprocket_positions.json', 'w', encoding='utf-8') as f:
        json.dump(output, f, indent=2, ensure_ascii=False)
    
    print(f"\n完整结果已保存到: bottom_sprocket_positions.json")
    
    return results

if __name__ == "__main__":
    calculate_bottom_sprocket_positions()
