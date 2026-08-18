"""
SolidWorks 插件 HTTP API 调用模块

用法:
    from sw_api_client import SWApi

    sw = SWApi()
    result = sw.list_part_equations()
    result = sw.ai_read_all_feature_dimensions()
    result = sw.ai_create_equation('离边', '60')
    result = sw.ai_link_dimension_to_equation('D2@草图1@零件.Part', '离边')
"""

import urllib.request
import json
from typing import Any, Optional, Dict, List

# 默认API地址
DEFAULT_API_URL = 'http://127.0.0.1:8789/api/sw-command-bridge'


class SWApi:
    """SolidWorks 插件 HTTP API 客户端"""

    def __init__(self, api_url: str = DEFAULT_API_URL, timeout: int = 60):
        self.api_url = api_url
        self.timeout = timeout

    def _call(self, action: str, **kwargs) -> Dict[str, Any]:
        """内部调用方法"""
        data = {'action': action, 'suppressUserDialogs': True, **kwargs}
        req = urllib.request.Request(
            self.api_url,
            data=json.dumps(data).encode(),
            headers={'Content-Type': 'application/json'}
        )
        with urllib.request.urlopen(req, timeout=self.timeout) as resp:
            return json.loads(resp.read())

    def _call_safe(self, action: str, **kwargs) -> Optional[Dict[str, Any]]:
        """安全调用，失败返回None"""
        try:
            result = self._call(action, **kwargs)
            if result.get('success'):
                return result
            else:
                print(f"[SWApi] {action} 失败: {result.get('message')}")
                return None
        except Exception as e:
            print(f"[SWApi] {action} 异常: {e}")
            return None

    # ========== 方程式 ==========

    def list_part_equations(self) -> Optional[Dict[str, Any]]:
        """列出当前零件的所有方程式"""
        return self._call('list_part_equations')

    def ai_create_equation(self, variable_name: str, expression: str, apply_now: bool = True) -> Optional[Dict[str, Any]]:
        """
        创建全局变量方程式

        Args:
            variable_name: 变量名，如 '离边', '中心距', '总长'
            expression: 表达式，如 '60', '95', '"D1@草图1"'
            apply_now: 是否立即重建模型
        """
        return self._call('ai_create_equation',
            variableName=variable_name,
            expression=expression,
            applyNow=apply_now
        )

    def ai_link_dimension_to_equation(self, dimension_full_name: str, variable_name: str, apply_now: bool = True) -> Optional[Dict[str, Any]]:
        """
        将尺寸关联到全局变量

        Args:
            dimension_full_name: 尺寸全名，如 'D2@草图1@零件名.Part'
            variable_name: 全局变量名
        """
        return self._call('ai_link_dimension_to_equation',
            dimensionFullName=dimension_full_name,
            variableName=variable_name,
            applyNow=apply_now
        )

    def ai_list_dimension_equation_links(self) -> Optional[Dict[str, Any]]:
        """列出尺寸与方程式的关联记忆"""
        return self._call('ai_list_dimension_equation_links')

    def apply_part_equation(self, variable: str, value: str, apply_now: bool = True) -> Optional[Dict[str, Any]]:
        """修改现有方程式值"""
        return self._call('apply_part_equation',
            equationVariable=variable,
            equationValue=value,
            applyNow=apply_now
        )

    def apply_fixed_beam_equations(self, design_length_mm: float, center_distance_mm: float = 95, tooth_key: str = '11') -> Optional[Dict[str, Any]]:
        """
        应用固定梁尺寸值（只按尺寸名 总长/离边/孔数/中心距 写入；缺任意一个即报错，不回退方程式）

        Args:
            design_length_mm: 设计总长(mm)
            center_distance_mm: 链轮中心距(mm)，默认95
            tooth_key: 齿型，默认11
        """
        return self._call('apply_fixed_beam_equations',
            designLengthMm=design_length_mm,
            centerDistanceMm=center_distance_mm,
            toothKey=tooth_key
        )

    # ========== 尺寸读取 ==========

    def ai_read_all_feature_dimensions(self) -> Optional[Dict[str, Any]]:
        """读取零件所有特征尺寸"""
        return self._call('ai_read_all_feature_dimensions')

    def read_part_drawing_dimensions(self, limit: int = 500, search: str = '') -> Optional[Dict[str, Any]]:
        """读取零件出图尺寸记录"""
        return self._call('read_part_drawing_dimensions',
            limit=limit,
            search=search
        )

    def get_sketch_dimensions(self, sketch_name: str = '草图1') -> Optional[List[Dict]]:
        """获取指定草图的尺寸"""
        result = self.ai_read_all_feature_dimensions()
        if not result:
            return None
        dims = [d for d in result.get('featureDimensions', [])
                if f'@{sketch_name}@' in d.get('dimensionFullName', '')]
        return dims

    # ========== 文档操作 ==========

    def get_active_document_path(self) -> Optional[Dict[str, Any]]:
        """获取当前活动文档路径"""
        return self._call('get_active_document_path')

    def open_document(self, path: str) -> Optional[Dict[str, Any]]:
        """打开SW文档"""
        return self._call('open_document', documentPath=path)

    def close_documents(self, paths: List[str]) -> Optional[Dict[str, Any]]:
        """关闭文档"""
        return self._call('close_documents', documentPaths=paths)

    # ========== 工具方法 ==========

    def ping(self) -> bool:
        """测试连接"""
        result = self._call_safe('ping')
        return result is not None

    def list_actions(self) -> Optional[Dict[str, Any]]:
        """列出所有可用actions"""
        return self._call('list_actions')

    def get_plugin_info(self) -> Optional[Dict[str, Any]]:
        """获取插件信息"""
        return self._call('get_plugin_host_info')

    # ========== 尺寸操作 ==========

    def rename_dimension(self, dimension_full_name: str, new_name: str, apply_now: bool = True) -> Optional[Dict[str, Any]]:
        """
        重命名尺寸的显示名称

        Args:
            dimension_full_name: 尺寸全名，如 'D3@草图1'
            new_name: 新的显示名称，如 '离边'
            apply_now: 是否立即重建模型
        """
        return self._call('rename_dimension',
            dimensionFullName=dimension_full_name,
            newName=new_name,
            applyNow=apply_now
        )

    def set_dimension_value(self, dimension_full_name: str, value_mm: float, apply_now: bool = True) -> Optional[Dict[str, Any]]:
        """
        修改尺寸的值

        Args:
            dimension_full_name: 尺寸全名，如 'D3@草图1'
            value_mm: 新的尺寸值（毫米）
            apply_now: 是否立即重建模型
        """
        return self._call('set_dimension_value',
            dimensionFullName=dimension_full_name,
            valueMm=value_mm,
            applyNow=apply_now
        )


# 快捷函数
def sw_call(action: str, **kwargs) -> Dict[str, Any]:
    """快捷调用"""
    return SWApi()._call(action, **kwargs)


def sw_call_safe(action: str, **kwargs) -> Optional[Dict[str, Any]]:
    """快捷安全调用"""
    return SWApi()._call_safe(action, **kwargs)


if __name__ == '__main__':
    # 测试
    sw = SWApi()
    print(f"连接测试: {sw.ping()}")

    # 列出方程式
    result = sw.list_part_equations()
    if result:
        print(f"方程式: {result.get('equations')}")

    # 读取尺寸
    result = sw.get_sketch_dimensions('草图1')
    if result:
        for d in result:
            print(f"  {d['dimensionName']} = {d['valueMm']} ({d['valueType']})")
