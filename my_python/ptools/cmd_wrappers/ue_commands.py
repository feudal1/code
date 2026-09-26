#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
UE 工具命令包装
"""
from ptools import register_command


@register_command('ue', 'start')
def ue_start_cmd():
    """启动 Unreal Engine 4 编辑器"""
    try:
        from ptools.ue_skill.ue_start import start_ue
        result = start_ue()
        print(result)
    except Exception as e:
        print(f"启动 UE 时出错：{e}")


@register_command('ue', 'import-fbx')
def ue_import_fbx_cmd():
    """导入 FBX 文件到 UE（清空 Meshes 后导入）"""
    try:
        from ptools.ue_skill.fbx_import import send_fbx_import_request
        result = send_fbx_import_request()
        print(result)
    except Exception as e:
        print(f"导入 FBX 时出错：{e}")


@register_command('ue', 'delete-materials')
def ue_delete_materials_cmd():
    """删除 Meshes 文件夹中的材质资产（跳过受保护资产，仅手动调用）"""
    try:
        from ptools.ue_skill.mat_ops import delete_materials_in_folder
        result = delete_materials_in_folder()
        print(result)
    except Exception as e:
        print(f"删除材质时出错：{e}")


@register_command('ue', 'copy-materials')
def ue_copy_materials_cmd():
    """将 Meshes 中的材质资产复制到 Materials 文件夹（不删除原件）"""
    try:
        from ptools.ue_skill.mat_ops import copy_materials_to_folder
        result = copy_materials_to_folder()
        print(result)
    except Exception as e:
        print(f"复制材质时出错：{e}")


@register_command('ue', 'move-textures')
def ue_move_textures_cmd():
    """将 Meshes 中的纹理移动到 Textures 文件夹"""
    try:
        from ptools.ue_skill.texture_ops import move_textures_to_folder
        result = move_textures_to_folder()
        print(result)
    except Exception as e:
        print(f"移动纹理时出错：{e}")


@register_command('ue', 'move-skeleton')
def ue_move_skeleton_cmd():
    """移动并重命名 Skeleton 到 /Game/Characters/Skeleton/Base_skeleton"""
    try:
        from ptools.ue_skill.skeleton_ops import move_and_rename_skeleton
        result = move_and_rename_skeleton()
        print(result)
    except Exception as e:
        print(f"移动骨骼时出错：{e}")


@register_command('ue', 'create-mat-instances')
def ue_create_mat_instances_cmd():
    """从 Textures 文件夹创建材质实例并绑定主材质"""
    try:
        from ptools.ue_skill.mat_instance import create_material_instances_from_textures
        result = create_material_instances_from_textures()
        print(result)
    except Exception as e:
        print(f"创建材质实例时出错：{e}")


@register_command('ue', 'replace-materials')
def ue_replace_materials_cmd():
    """把模型材质槽替换为按贴图新建的材质实例（按旧材质的贴图匹配，同贴图多槽共用）"""
    try:
        from ptools.ue_skill.mat_instance import replace_mesh_materials_with_new_instances
        result = replace_mesh_materials_with_new_instances()
        print(result)
    except Exception as e:
        print(f"替换模型材质时出错：{e}")


@register_command('ue', 'import-pipeline')
def ue_import_pipeline_cmd(fbx_path: str = ""):
    """完整导入流水线：FBX → 移骨骼 → 导入 tex_ascii 并建材质实例"""
    try:
        from ptools.ue_skill.fbx_total import import_fbx_and_create_material_instances
        result = import_fbx_and_create_material_instances(fbx_path)
        print(result)
    except Exception as e:
        print(f"执行导入流水线时出错：{e}")


@register_command('ue', 'cook')
def ue_cook_cmd():
    """Cook 工程 WindowsNoEditor"""
    try:
        from ptools.ue_skill.file_ops import cook_windows_no_editor
        result = cook_windows_no_editor()
        print(result)
    except Exception as e:
        print(f"Cook 时出错：{e}")


@register_command('ue', 'build-sifu-mod')
def ue_build_sifu_mod_cmd():
    """把已 Cook 的 Characters 打成 UnrealPak，复制到 ~mods"""
    try:
        from ptools.ue_skill.file_ops import build_sifu_mod
        result = build_sifu_mod()
        print(result)
    except Exception as e:
        print(f"打包 Sifu MOD 时出错：{e}")


@register_command('ue', 'finish-sifu-mod')
def ue_finish_sifu_mod_cmd(fbx_path: str = ""):
    """导入 FBX、绑定材质、Cook、打包到 ~mods"""
    try:
        from ptools.ue_skill.file_ops import finish_sifu_mod
        result = finish_sifu_mod(fbx_path)
        print(result)
    except Exception as e:
        print(f"收尾 Sifu MOD 时出错：{e}")


@register_command('ue', 'start-sifu')
def ue_start_sifu_cmd():
    """启动 Sifu 游戏"""
    try:
        from ptools.ue_skill.sifu_start import start_sifu
        result = start_sifu()
        print(result)
    except Exception as e:
        print(f"启动 Sifu 时出错：{e}")
