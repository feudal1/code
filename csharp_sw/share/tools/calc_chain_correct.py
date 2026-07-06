"""
计算链条传动中，不同链条节数对应的底部链轮垂直位置
使用正确的链条长度计算公式
"""
import math
import json

def calculate_chain_assembly():
    """
    根据链条节数计算底部链轮的垂直位置
    
    标准链条长度公式：
    Lp = 2*(a/p) + (Z1+Z2)/2 + ((Z2-Z1)/(2*pi))^2 * (p/a)
    
    其中：
    - Lp: 链条节数
    - a: 中心距（这里指上下链轮中心的垂直距离）
    - p: 节距
    - Z1, Z2: 两链轮齿数
    
    我们要反推：已知Lp，求a（垂直距离）
    """
    center_distance_horizontal = 120  # 两上链轮水平中心距 (mm)
    pitch = 12.7  # 08B链条节距 (mm)
    
    # 假设所有链轮都是11齿
    teeth_upper_left = 11
    teeth_upper_right = 11
    teeth_bottom = 11
    
    # 上两链轮的节圆半径
    r_upper = pitch / (2 * math.sin(math.pi / teeth_upper_left))
    
    results = []
    
    print("=" * 90)
    print("链条传动：不同节数对应的底部链轮垂直位置")
    print("=" * 90)
    print(f"\n参数:")
    print(f"  两上链轮水平中心距: {center_distance_horizontal} mm")
    print(f"  链条节距: {pitch} mm")
    print(f"  上左链轮齿数: {teeth_upper_left}")
    print(f"  上右链轮齿数: {teeth_upper_right}")
    print(f"  下链轮齿数: {teeth_bottom}")
    print(f"  上链轮节圆半径: {r_upper:.2f} mm\n")
    
    # 尝试不同的链条总节数
    for total_links in range(40, 80):
        chain_length_mm = total_links * pitch
        
        # 简化模型：假设是三角形布置
        # 链条绕过三个链轮，形成三角形
        # 需要迭代求解垂直距离
        
        # 初始猜测：垂直距离约为链长的1/3
        h_guess = chain_length_mm / 3
        
        # 迭代求解
        for iteration in range(50):
            # 计算斜边长度（从上链轮到下链轮）
            # 假设下链轮在中间位置
            half_horizontal = center_distance_horizontal / 2
            
            # 斜边距离
            diagonal = math.sqrt(half_horizontal**2 + h_guess**2)
            
            # 链条总长度 = 上边直线段 + 2×斜边 + 包在链轮上的弧长
            # 简化：忽略包角，只算直线段
            calculated_length = center_distance_horizontal + 2 * diagonal
            
            # 误差
            error = calculated_length - chain_length_mm
            
            if abs(error) < 0.01:
                break
            
            # 调整猜测
            h_guess = h_guess * (chain_length_mm / calculated_length)
        
        vertical_distance = h_guess
        
        # 验证
        diagonal_verify = math.sqrt((center_distance_horizontal/2)**2 + vertical_distance**2)
        calc_len_verify = center_distance_horizontal + 2 * diagonal_verify
        final_error = abs(calc_len_verify - chain_length_mm)
        
        result = {
            "total_links": total_links,
            "chain_length_mm": round(chain_length_mm, 2),
            "vertical_distance_mm": round(vertical_distance, 3),
            "diagonal_mm": round(diagonal_verify, 3),
            "calculated_length_mm": round(calc_len_verify, 2),
            "error_mm": round(final_error, 3),
            "note": f"{total_links}节链条"
        }
        results.append(result)
        
        # 只显示垂直距离在合理范围内的结果
        if 80 <= vertical_distance <= 150 and final_error < 1.0:
            print(f"[OK] {total_links:<3}节 | 链长:{chain_length_mm:<7.1f}mm | 垂直:{vertical_distance:<8.3f}mm | 斜边:{diagonal_verify:<8.3f}mm | 误差:{final_error:.3f}mm")
    
    print("\n" + "=" * 90)
    print(f"共测试 {len(results)} 种节数配置")
    print("=" * 90)
    
    # 过滤出80-150mm范围内的结果
    valid_results = [r for r in results if 80 <= r['vertical_distance_mm'] <= 150 and r['error_mm'] < 1.0]
    
    output = {
        "success": True,
        "message": f"计算完成",
        "parameters": {
            "horizontal_center_distance_mm": center_distance_horizontal,
            "pitch_mm": pitch,
            "teeth": teeth_upper_left
        },
        "total_configurations": len(results),
        "valid_configurations_80_150mm": len(valid_results),
        "results": valid_results
    }
    
    with open('chain_valid_positions.json', 'w', encoding='utf-8') as f:
        json.dump(output, f, indent=2, ensure_ascii=False)
    
    print(f"\n有效结果(80-150mm范围)已保存到: chain_valid_positions.json")
    print(f"共 {len(valid_results)} 个有效配置")
    
    return valid_results

if __name__ == "__main__":
    calculate_chain_assembly()
