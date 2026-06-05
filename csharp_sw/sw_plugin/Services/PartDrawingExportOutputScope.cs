using System;



namespace SolidWorksAddinStudy.Services

{

    /// <summary>

    /// 零件出图状态页经桥接批量/单件导出时启用：展开与工程图 DWG 落在母装配体侧目录；

    /// 进入时一次性绑定当前装配体为母装配体（<see cref="MotherAssemblyContext"/>），离开即清除。

    /// 工具栏或命令页直接执行 <c>exportdwg</c> / <c>drw2dwg</c> / <c>asm_all_drw2dwg</c> 时不进入此作用域；

    /// <c>part_drawing_bulk_drw2dwg</c> 在插件内自行进入本作用域。

    /// </summary>

    public static class PartDrawingExportOutputScope

    {

        [ThreadStatic]

        private static int _nestDepth;



        public static bool UseMotherAssemblyOutputRoot => _nestDepth > 0;



        public static IDisposable Enter(string? motherAssemblyFullPath = null)

        {

            _nestDepth++;

            return new Scope(motherAssemblyFullPath);

        }



        private sealed class Scope : IDisposable

        {

            private readonly IDisposable _motherScope;



            public Scope(string? motherAssemblyFullPath)

            {

                _motherScope = MotherAssemblyContext.EnterScope(motherAssemblyFullPath);

            }



            public void Dispose()

            {

                _motherScope.Dispose();

                if (_nestDepth > 0)

                {

                    _nestDepth--;

                }

            }

        }

    }

}

