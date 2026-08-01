using System;
using System.Collections.Generic;
using System.Linq;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 配合模板命令作用域：桥接/TS 执行 register/restore 前注入 templateId 与可选 mateNames 筛选。
    /// </summary>
    public static class MateAnnotationTemplateScope
    {
        [ThreadStatic]
        private static int _nestDepth;

        [ThreadStatic]
        private static string? _templateId;

        [ThreadStatic]
        private static List<string>? _mateNames;

        public static string? CurrentTemplateId =>
            _nestDepth > 0 ? _templateId : null;

        /// <summary>重建配合时可选：仅处理这些 mate 名；null/空表示模板内全部。</summary>
        public static IReadOnlyList<string>? CurrentMateNamesFilter =>
            _nestDepth > 0 ? _mateNames : null;

        public static IDisposable Enter(string? templateId, IReadOnlyList<string>? mateNames = null)
        {
            _nestDepth++;
            string? previousTemplateId = _templateId;
            List<string>? previousMateNames = _mateNames;

            if (!string.IsNullOrWhiteSpace(templateId))
            {
                _templateId = templateId.Trim();
            }

            if (mateNames != null && mateNames.Count > 0)
            {
                _mateNames = mateNames
                    .Select(n => n?.Trim() ?? "")
                    .Where(n => n.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (_mateNames.Count == 0)
                {
                    _mateNames = null;
                }
            }
            else
            {
                _mateNames = null;
            }

            return new Scope(previousTemplateId, previousMateNames);
        }

        private sealed class Scope : IDisposable
        {
            private readonly string? _previousTemplateId;
            private readonly List<string>? _previousMateNames;

            public Scope(string? previousTemplateId, List<string>? previousMateNames)
            {
                _previousTemplateId = previousTemplateId;
                _previousMateNames = previousMateNames;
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
                    _mateNames = _previousMateNames;
                }
                else
                {
                    _templateId = _previousTemplateId;
                    _mateNames = _previousMateNames;
                }
            }
        }
    }
}
