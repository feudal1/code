using System;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 配合模板命令作用域：桥接/TS 执行 register/restore 前注入 templateId。
    /// </summary>
    public static class MateAnnotationTemplateScope
    {
        [ThreadStatic]
        private static int _nestDepth;

        [ThreadStatic]
        private static string? _templateId;

        public static string? CurrentTemplateId =>
            _nestDepth > 0 ? _templateId : null;

        public static IDisposable Enter(string? templateId)
        {
            _nestDepth++;
            string? previous = _templateId;
            if (!string.IsNullOrWhiteSpace(templateId))
            {
                _templateId = templateId.Trim();
            }

            return new Scope(previous);
        }

        private sealed class Scope : IDisposable
        {
            private readonly string? _previousTemplateId;

            public Scope(string? previousTemplateId)
            {
                _previousTemplateId = previousTemplateId;
            }

            public void Dispose()
            {
                if (_nestDepth > 0)
                {
                    _nestDepth--;
                }

                if (_nestDepth == 0)
                {
                    _templateId = _previousTemplateId;
                }
            }
        }
    }
}
