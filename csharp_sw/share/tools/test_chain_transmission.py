"""
链传动计算服务测试脚本
用于验证 ChainTransmissionService 的计算逻辑
"""
import math
import json

def calculate_chain_positions(pitch_circle_diameter, tooth_count, center_distance, range_start, range_end):
    """
    计算链传动电机位置（Python版本，用于验证C#实现）
    
    参数:
        pitch_circle_diameter: 节圆直径 (mm)
        tooth_count: 齿数
        center_distance: 两链轮中心距 (mm)
        range_start: 起始距离 (mm)
        range_end: 结束距离 (mm)
    
    返回:
        计算结果列表
    """
    results = []
    
    # 从起始到结束，每隔1mm计算一次
    for motor_dist in range(int(range_start), int(range_end) + 1):
        horizontal_dist = float(motor_dist)
        
        # 计算链条与水平线的夹角
        angle_rad = math.atan(center_distance / horizontal_dist)
        angle_deg = angle_rad * 180.0 / math.pi
        
        # 电机中心到两节圆中心连线的垂直距离
        vertical_dist = center_distance * math.sin(angle_rad)
        
        results.append({
            "motor_distance_mm": round(horizontal_dist, 1),
            "pitch_circle_diameter_mm": round(pitch_circle_diameter, 2),
            "tooth_count": tooth_count,
            "center_distance_mm": round(center_distance, 2),
            "vertical_distance_mm": round(vertical_dist, 3),
            "chain_angle_degrees": round(angle_deg, 3),
            "note": f"电机距链轮{horizontal_dist:.1f}mm时的位置"
        })
    
    return results

if __name__ == "__main__":
    # 测试参数（用户提供的参数）
    pitch_circle_diameter = 45.16  # mm
    tooth_count = 11
    center_distance = 120  # mm
    range_start = 80  # mm
    range_end = 150  # mm
    
    print("=" * 80)
    print("链传动齿轮位置计算 - Python验证")
    print("=" * 80)
    print(f"\n输入参数:")
    print(f"  节圆直径: {pitch_circle_diameter} mm")
    print(f"  齿数: {tooth_count}")
    print(f"  中心距: {center_distance} mm")
    print(f"  计算范围: {range_start} - {range_end} mm")
    print()
    
    # 执行计算
    results = calculate_chain_positions(
        pitch_circle_diameter, 
        tooth_count, 
        center_distance, 
        range_start, 
        range_end
    )
    
    print(f"共计算 {len(results)} 个位置点\n")
    print("-" * 80)
    print(f"{'电机距离(mm)':<12} {'垂直距离(mm)':<15} {'链条角度(°)':<12}")
    print("-" * 80)
    
    # 显示前5个和后5个结果
    for i, result in enumerate(results):
        if i < 5 or i >= len(results) - 5:
            print(f"{result['motor_distance_mm']:<12.1f} "
                  f"{result['vertical_distance_mm']:<15.3f} "
                  f"{result['chain_angle_degrees']:<12.3f}")
        elif i == 5:
            print("...")
    
    print("-" * 80)
    
    # 导出为JSON格式（模拟API响应）
    api_response = {
        "success": True,
        "message": f"计算完成，共{len(results)}个位置点",
        "count": len(results),
        "results": results
    }
    
    print("\n完整JSON输出（前3条）:")
    print(json.dumps(api_response["results"][:3], indent=2, ensure_ascii=False))
    
    # 保存到文件
    output_file = "chain_transmission_test_results.json"
    with open(output_file, 'w', encoding='utf-8') as f:
        json.dump(api_response, f, indent=2, ensure_ascii=False)
    
    print(f"\n完整结果已保存到: {output_file}")
    print("=" * 80)
