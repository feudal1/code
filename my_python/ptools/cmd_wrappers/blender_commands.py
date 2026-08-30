#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Blender 工具命令包装
"""
from ptools import register_command


@register_command('blender', 'start')
def blender_start_cmd():
    """启动 Blender 程序"""
    try:
        from ptools.blender_skill.blender_start import start_blender
        result = start_blender()
        print(result)
    except Exception as e:
        print(f"启动 Blender 时出错：{e}")


@register_command('blender', 'delete-all')
def blender_delete_all_cmd():
    """删除 Blender 场景中的所有对象"""
    try:
        from ptools.blender_skill.delete_all_objects import delete_all_objects
        result = delete_all_objects()
        print(result)
    except Exception as e:
        print(f"删除对象时出错：{e}")


@register_command('blender', 'import-pmx')
def blender_import_pmx_cmd(filepath: str = ""):
    """导入 PMX 模型（整体放大 100 倍：仅顶层对象乘 100，子级跟随；场景单位 0.01，视口远裁剪 3000 m，不自动执行 CATS 修复）"""
    try:
        from ptools.blender_skill.import_pmx import import_pmx
        result = import_pmx(filepath)
        print(result)
    except Exception as e:
        print(f"导入 PMX 时出错：{e}")


@register_command('blender', 'model-fix')
def blender_model_fix_cmd():
    """修复当前 Blender 场景中的 CATS 模型"""
    try:
        from ptools.blender_skill.model_fix import fix_model
        result = fix_model()
        print(result)
    except Exception as e:
        print(f"修复 Blender 模型时出错：{e}")


@register_command('blender', 'setup-units')
def blender_setup_units_cmd():
    """设置场景单位 0.01（1单位=1cm）并调整视口裁剪平面（在 model-fix 之后执行）"""
    try:
        from ptools.blender_skill.setup_scene_units import setup_scene_units
        result = setup_scene_units()
        print(result)
    except Exception as e:
        print(f"设置场景单位时出错：{e}")

@register_command('blender', 'import-psk')
def blender_import_psk_cmd():
    """导入 PSK / PSKX 模型到 Blender"""
    try:
        from ptools.blender_skill.import_psk import import_psk
        result = import_psk()
        print(result)
    except Exception as e:
        print(f"导入 PSK 时出错：{e}")


@register_command('blender', 'install-deps')
def blender_install_deps_cmd():
    """将 Blender HTTP 服务依赖安装到 Blender 2.93 内置 Python。"""
    try:
        from ptools.blender_skill.blender_start import install_blender_dependencies
        result = install_blender_dependencies()
        print(result)
    except Exception as e:
        print(f"安装 Blender 依赖时出错：{e}")


@register_command('blender', 'package-addon')
def blender_package_addon_cmd():
    """重新生成 Blender server 插件 ZIP。"""
    try:
        from ptools.blender_skill.blender_addon import build_blender_server_addon
        result = build_blender_server_addon()
        print(result)
    except Exception as e:
        print(f"生成 Blender 插件 ZIP 时出错：{e}")
