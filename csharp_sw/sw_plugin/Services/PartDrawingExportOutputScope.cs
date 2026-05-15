using System;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件出图状态页经桥接批量/单件导出时启用：展开与工程图 DWG 落在母装配体侧目录；
    /// 工具栏或命令页直接执行 <c>exportdwg</c> / <c>drw2dwg</c> 时不进入此作用域，输出落在各零件目录。
    /// </summary>
    public static class PartDrawingExportOutputScope
    {
        [ThreadStatic]
        private static int _nestDepth;

        public static bool UseMotherAssemblyOutputRoot => _nestDepth > 0;

        public static IDisposable Enter()
        {
            _nestDepth++;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose()
            {
                if (_nestDepth > 0)
                {
                    _nestDepth--;
                }
            }
        }
    }
}
