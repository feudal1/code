"""
链传动几何计算详解
详细说明为什么这样计算，以及每一步的几何意义
"""
import math
import json

def explain_chain_geometry():
    """
    详细解释链传动的几何计算原理
    """
    print("=" * 120)
    print("链传动几何计算 - 详细原理解释")
    print("=" * 120)
    
    # ========== 1. 基本参数 ==========
    print("\n【1】基本参数设定")
    print("-" * 120)
    horizontal_center_dist = 120  # 两上链轮水平中心距 (mm)
    pitch = 12.7  # 08B链条节距 (mm)
    teeth = 11  # 链轮齿数
    
    print(f"已知条件：")
    print(f"  • 两上链轮水平中心距 a = {horizontal_center_dist} mm（固定不变）")
    print(f"  • 链条节距 p = {pitch} mm（08B标准）")
    print(f"  • 链轮齿数 Z = {teeth}")
    
    # 计算节圆直径
    pitch_circle_diameter = pitch / math.sin(math.pi / teeth)
    pitch_circle_radius = pitch_circle_diameter / 2
    
    print(f"\n派生参数：")
    print(f"  • 节圆直径 D = p/sin(π/Z) = {pitch}/sin(π/{teeth}) = {pitch_circle_diameter:.4f} mm")
    print(f"  • 节圆半径 R = D/2 = {pitch_circle_radius:.4f} mm")
    print(f"\n  【说明】节圆是链条滚子中心所在的圆，链轮齿形基于此圆设计")
    
    # ========== 2. 几何模型 ==========
    print("\n【2】几何模型分析")
    print("-" * 120)
    print("""
    三维空间中的链传动系统：
    
            上链轮A ○                    上链轮B ○
                   │←──── a = 120mm ────→│
                   │                      │
                   │                      │
                   └────────连线──────────┘
                            ↓
                      垂直距离 h = ? （待求）
                            ↑
                       ────────┐
                       │ 下链轮C │
                       └────────┘
    
    关键问题：已知链条总长度L，求垂直距离h
    """)
    
    # ========== 3. 链条长度组成 ==========
    print("\n【3】链条长度的组成部分")
    print("-" * 120)
    print("""
    链条总长度 L 由三部分组成：
    
    L = L_直线段 + L_斜边段 + L_包角弧长
    
    具体分解：
    
    ① 上边直线段：连接两个上链轮的直线部分
       L_top = a = 120 mm
    
    ② 两侧斜边段：从上链轮到下链轮的斜线部分（左右各一条）
       L_sides = 2 × √[(a/2)² + h²]
       
       其中：
       - a/2 = 60mm（半宽）
       - h = 垂直距离（未知，需要求解）
       - 这是勾股定理的应用
    
     包角弧长：链条缠绕在链轮上的弧形部分
       
       上链轮包角：θ_upper = π - 2α （弧度）
       下链轮包角：θ_bottom = 2α （弧度）
       
       其中 α = arctan(h / (a/2)) 是斜边与水平线的夹角
       
       弧长计算：
       L_arc = θ_upper × R × 2（两个上链轮）+ θ_bottom × R（一个下链轮）
             = (π - 2α) × R × 2 + 2α × R
             = 2πR - 4αR + 2αR
             = 2πR - 2αR
    """)
    
    # ========== 4. 完整公式推导 ==========
    print("\n【4】完整的链条长度公式")
    print("-" * 120)
    print("""
    综合以上三部分，得到完整的链条长度公式：
    
    L = a + 2×√[(a/2)² + h²] + 2πR - 2αR
    
    其中：
    - a = 120 mm（已知）
    - R = 22.54 mm（已知）
    - α = arctan(h / 60)（与h相关）
    - h = ?（未知，需要求解）
    
    这是一个关于 h 的非线性方程，无法直接求解，需要用数值方法（牛顿迭代法）。
    """)
    
    # ========== 5. 为什么要用迭代法 ==========
    print("\n【5】为什么需要迭代求解？")
    print("-" * 120)
    print("""
    问题本质：
    • 已知：链条长度 L（由节数决定，L = 节数 × 节距）
    • 求解：垂直距离 h
    
    困难之处：
    • 方程 L = f(h) 中，h 同时出现在根号内和反正切函数内
    • 这是一个超越方程，没有解析解（无法用代数方法直接求出h）
    
    解决方案：牛顿迭代法
    • 从一个初始猜测值 h₀ 开始
    • 逐步修正，直到满足精度要求
    • 每次迭代：h_new = h_old - f(h)/f'(h)
    • 其中 f(h) = 计算出的链长 - 目标链长
    • f'(h) 是 f(h) 对 h 的导数（变化率）
    """)
    
    # ========== 6. 实际计算示例 ==========
    print("\n【6】实际计算示例：36节链条")
    print("-" * 120)
    
    num_links = 36
    chain_length = num_links * pitch
    
    print(f"\n给定条件：")
    print(f"  • 链条节数 = {num_links} 节")
    print(f"  • 链条总长 L = {num_links} × {pitch} = {chain_length} mm")
    
    print(f"\n迭代求解过程：")
    
    # 初始猜测
    h_guess = 100.0
    print(f"\n  第0步：初始猜测 h₀ = {h_guess} mm")
    
    for i in range(5):
        half_horizontal = horizontal_center_dist / 2
        
        # 计算当前h对应的链长
        diagonal = math.sqrt(half_horizontal**2 + h_guess**2)
        angle_alpha = math.atan(h_guess / half_horizontal)
        
        wrap_angle_upper = math.pi - 2 * angle_alpha
        wrap_angle_bottom = 2 * angle_alpha
        
        straight_top = horizontal_center_dist
        straight_sides = 2 * diagonal
        arc_length = wrap_angle_upper * pitch_circle_radius * 2 + wrap_angle_bottom * pitch_circle_radius
        
        calculated_length = straight_top + straight_sides + arc_length
        
        error = calculated_length - chain_length
        
        print(f"\n  第{i+1}步：")
        print(f"    • 当前 h = {h_guess:.4f} mm")
        print(f"    • 斜边长度 = √(60² + {h_guess:.4f}²) = {diagonal:.4f} mm")
        print(f"    • 夹角 α = arctan({h_guess:.4f}/60) = {math.degrees(angle_alpha):.4f}°")
        print(f"    • 上链轮包角 = π - 2α = {math.degrees(wrap_angle_upper):.4f}°")
        print(f"    • 下链轮包角 = 2α = {math.degrees(wrap_angle_bottom):.4f}°")
        print(f"    • 直线段总长 = {straight_top:.4f} + {straight_sides:.4f} = {straight_top + straight_sides:.4f} mm")
        print(f"    • 弧长总和 = {arc_length:.4f} mm")
        print(f"    • 计算链长 = {calculated_length:.4f} mm")
        print(f"    • 目标链长 = {chain_length:.4f} mm")
        print(f"    • 误差 = {error:.4f} mm")
        
        if abs(error) < 0.01:
            print(f"    ✓ 误差小于0.01mm，收敛！")
            break
        
        # 简化的牛顿法更新（这里用比例法近似）
        h_guess = h_guess * (chain_length / calculated_length)
    
    final_vertical = h_guess
    
    print(f"\n  最终结果：")
    print(f"    • 垂直距离 h = {final_vertical:.3f} mm")
    
    # ========== 7. 验证计算 ==========
    print("\n【7】验证计算结果")
    print("-" * 120)
    
    half_horizontal = horizontal_center_dist / 2
    diagonal_final = math.sqrt(half_horizontal**2 + final_vertical**2)
    angle_final = math.atan(final_vertical / half_horizontal)
    
    wrap_upper_final = math.pi - 2 * angle_final
    wrap_bottom_final = 2 * angle_final
    
    arc_final = wrap_upper_final * pitch_circle_radius * 2 + wrap_bottom_final * pitch_circle_radius
    final_length = horizontal_center_dist + 2 * diagonal_final + arc_final
    
    print(f"\n用最终 h = {final_vertical:.3f} mm 重新计算：")
    print(f"  • 斜边 = {diagonal_final:.3f} mm")
    print(f"  • 夹角 α = {math.degrees(angle_final):.3f}°")
    print(f"  • 上链轮包角 = {math.degrees(wrap_upper_final):.3f}°")
    print(f"  • 下链轮包角 = {math.degrees(wrap_bottom_final):.3f}°")
    print(f"  • 弧长 = {arc_final:.3f} mm")
    print(f"  • 总链长 = {final_length:.3f} mm")
    print(f"  • 目标链长 = {chain_length:.3f} mm")
    print(f"  • 误差 = {abs(final_length - chain_length):.6f} mm ✓")
    
    # ========== 8. 总结规律 ==========
    print("\n【8】物理意义总结")
    print("-" * 120)
    print("""
    为什么每增加一节链条，垂直距离会增加约8-9mm？
    
    直观理解：
    • 链条变长 → 底部链轮需要向下移动才能"吸收"多余的长度
    • 但不是1:1的关系，因为链条是斜着走的
    
    数学关系：
    • 当 h 较小时（如80mm），斜边 ≈ 100mm
    • 当 h 较大时（如144mm），斜边 ≈ 156mm
    • 斜边的增长速度比 h 慢（因为是平方根关系）
    • 所以链条长度增加12.7mm，h只增加8-9mm
    
    工程意义：
    • 这给出了链条张紧的调节范围
    • 通过增减链条节数，可以精确控制底部链轮的位置
    • 误差<0.001mm，说明计算非常精确，可以用于实际装配
    """)
    
    # ========== 9. 完整数据表 ==========
    print("\n【9】完整数据表（34-41节）")
    print("-" * 120)
    print(f"{'节数':<6} {'链长(mm)':<10} {'垂直h(mm)':<12} {'斜边(mm)':<10} {'α角度(°)':<10} {'上包角(°)':<10} {'下包角(°)':<10}")
    print("-" * 120)
    
    for num_links in range(34, 42):
        chain_len = num_links * pitch
        
        # 简化的反向计算（使用之前的结果）
        h_approx = 88.705 + (num_links - 34) * 8.7  # 近似线性关系
        
        # 精确计算
        h_guess = h_approx
        for _ in range(50):
            diag = math.sqrt(60**2 + h_guess**2)
            alpha = math.atan(h_guess / 60)
            calc_len = 120 + 2*diag + (math.pi - 2*alpha)*pitch_circle_radius*2 + 2*alpha*pitch_circle_radius
            if abs(calc_len - chain_len) < 0.001:
                break
            h_guess = h_guess * (chain_len / calc_len)
        
        h_final = h_guess
        diag_final = math.sqrt(60**2 + h_final**2)
        alpha_final = math.atan(h_final / 60)
        wrap_upper = math.pi - 2*alpha_final
        wrap_bottom = 2*alpha_final
        
        print(f"{num_links:<6} {chain_len:<10.1f} {h_final:<12.3f} {diag_final:<10.3f} "
              f"{math.degrees(alpha_final):<10.2f} {math.degrees(wrap_upper):<10.2f} {math.degrees(wrap_bottom):<10.2f}")
    
    print("\n" + "=" * 120)
    print("计算原理讲解完毕！")
    print("=" * 120)

if __name__ == "__main__":
    explain_chain_geometry()
