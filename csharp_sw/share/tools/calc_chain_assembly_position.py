"""
计算链条传动中，不同链条节数对应的底部链轮垂直位置
已知：两上链轮中心距120mm固定，按每节12.7mm叠加链条长度
求：底部链轮到两上链轮中心连线的垂直距离
"""
import math
import json

def calculate_chain_length_and_position():
    """
    根据链条节数计算底部链轮的垂直位置
    
    几何关系：
    - 两上链轮中心距 a = 120mm（固定）
    - 链条总长度 L = 节数 × 节距
    - 底部链轮垂直距离 h = ?（待求）
    
    链条长度公式（近似）：
    L ≈ 2h + π(R1+R2) + (a²)/(4h)
    
    其中 R1=R2=节圆半径（假设上下链轮相同）
    """
    center_distance = 120  # 两上链轮中心距 (mm)
    pitch = 12.7  # 08B链条节距 (mm)
    start_links = 6  # 最少链条节数（估算）
    end_links = 15  # 最多链条节数
    
    # 链轮参数（假设上下链轮都是11齿）
    teeth = 11
    pitch_circle_diameter = pitch / math.sin(math.pi / teeth)
    pitch_circle_radius = pitch_circle_diameter / 2
    
    results = []
    
    print("=" * 90)
    print("链条传动：不同节数对应的底部链轮垂直位置计算")
    print("=" * 90)
    print(f"\n已知参数:")
    print(f"  两上链轮中心距: {center_distance} mm (固定)")
    print(f"  链条节距: {pitch} mm")
    print(f"  链轮齿数: {teeth} 齿")
    print(f"  节圆直径: {pitch_circle_diameter:.2f} mm")
    print(f"  节圆半径: {pitch_circle_radius:.2f} mm\n")
    
    for num_links in range(start_links, end_links + 1):
        chain_length = num_links * pitch
        
        # 使用迭代法求解垂直距离 h
        # 链条长度公式: L = 2h + π(R1+R2) + a²/(4h)
        # 简化为: L = 2h + 2πR + a²/(4h)
        
        # 初始猜测
        h_guess = chain_length / 2 - math.pi * pitch_circle_radius
        
        # 牛顿迭代法求解
        for _ in range(20):
            f_h = 2 * h_guess + 2 * math.pi * pitch_circle_radius + (center_distance**2) / (4 * h_guess) - chain_length
            f_prime_h = 2 - (center_distance**2) / (4 * h_guess**2)
            
            if abs(f_prime_h) < 1e-10:
                break
            
            h_new = h_guess - f_h / f_prime_h
            
            if abs(h_new - h_guess) < 0.001:
                break
            
            h_guess = h_new
        
        vertical_distance = h_guess
        
        # 验证计算
        calculated_length = 2 * vertical_distance + 2 * math.pi * pitch_circle_radius + (center_distance**2) / (4 * vertical_distance)
        error = abs(calculated_length - chain_length)
        
        result = {
            "chain_links": num_links,
            "chain_length_mm": round(chain_length, 2),
            "vertical_distance_mm": round(vertical_distance, 3),
            "calculated_length_mm": round(calculated_length, 2),
            "error_mm": round(error, 3),
            "note": f"{num_links}节链条，总长{chain_length:.1f}mm"
        }
        results.append(result)
        
        if num_links <= start_links + 3 or num_links >= end_links - 2:
            status = "OK" if error < 0.1 else "WARN"
            print(f"[{status}] 第{num_links:<2}节 | 链长: {chain_length:<7.1f}mm | 垂直距离: {vertical_distance:<8.3f}mm | 误差: {error:.3f}mm")
        elif num_links == start_links + 4:
            print("...")
    
    print("\n" + "=" * 90)
    print(f"共计算 {len(results)} 种链条节数")
    print("=" * 90)
    
    # 导出JSON
    output = {
        "success": True,
        "message": f"计算完成，共{len(results)}种配置",
        "parameters": {
            "center_distance_mm": center_distance,
            "pitch_mm": pitch,
            "teeth": teeth,
            "pitch_circle_diameter_mm": round(pitch_circle_diameter, 2),
            "chain_links_range": f"{start_links}-{end_links}"
        },
        "count": len(results),
        "results": results
    }
    
    with open('chain_assembly_positions.json', 'w', encoding='utf-8') as f:
        json.dump(output, f, indent=2, ensure_ascii=False)
    
    print(f"\n完整结果已保存到: chain_assembly_positions.json")
    
    return results

if __name__ == "__main__":
    calculate_chain_length_and_position()
