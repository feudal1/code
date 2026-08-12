// CaxaGeometryAnnotation.cpp - 读取当前 CAXA 选中的直线/圆弧几何特征
#include "stdafx.h"
#include "CaxaGeometryAnnotation.h"
#include "MyCaxaCommands.h"
#include "MyCaxaSelection.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "crxdb.h"
#include "dbents.h"
#include "dbdim.h"
#include <cmath>
#include <cstdio>
#include <string>
#include <vector>

static std::string GeometryJsonEscape(const std::string& value)
{
    std::string out;
    for (size_t i = 0; i < value.size(); ++i)
    {
        const char c = value[i];
        if (c == '\\' || c == '"') { out += '\\'; out += c; }
        else if (c == '\n') out += "\\n";
        else if (c == '\r') out += "\\r";
        else out += c;
    }
    return out;
}

static std::string GeometryNumber(double value)
{
    char buf[64] = {};
    sprintf_s(buf, "%.6f", value);
    return buf;
}

static std::string GeometryWideToUtf8(const CxCHAR* value)
{
    if (!value || !*value) return std::string();
    const int length = WideCharToMultiByte(CP_UTF8, 0, value, -1, NULL, 0, NULL, NULL);
    if (length <= 1) return std::string();
    std::string result(static_cast<size_t>(length - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, value, -1, &result[0], length - 1, NULL, NULL);
    return result;
}

static std::wstring GeometryUtf8ToWide(const std::string& value)
{
    if (value.empty()) return std::wstring();
    const int length = MultiByteToWideChar(CP_UTF8, 0, value.c_str(), -1, NULL, 0);
    if (length <= 1) return std::wstring();
    std::wstring result(static_cast<size_t>(length - 1), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, value.c_str(), -1, &result[0], length - 1);
    return result;
}

static double GeometryDistance(const CRxGePoint3d& a, const CRxGePoint3d& b)
{
    const double dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
    return sqrt(dx * dx + dy * dy + dz * dz);
}

static std::string GeometryPoint(const CRxGePoint3d& p)
{
    return "[" + GeometryNumber(p.x) + "," + GeometryNumber(p.y) + "," + GeometryNumber(p.z) + "]";
}

void CmdReadSelectedGeometry()
{
    MyCaxaMarkCommandEntered();
    MyCaxaBridgeTrace(_T("CmdReadSelectedGeometry: enter thread=%u"), GetCurrentThreadId());
    crx_name ss = {};
    const int selectionResult = MyCaxaAcquireUserSelection(_T("\n选择要读取的线条和对应标注: "), ss);
    MyCaxaBridgeTrace(
        _T("CmdReadSelectedGeometry: acquire rt=%d bridgeHandles=%d http=%d"),
        selectionResult,
        MyCaxaHasBridgeSelectionHandles() ? 1 : 0,
        MyCaxaIsBridgeHttpInvocation() ? 1 : 0);
    if (selectionResult != RTNORM)
    {
        MyCaxaBridgeTrace(_T("CmdReadSelectedGeometry: selection failed rt=%d"), selectionResult);
        MyCaxaCmdMsg(_T("\n未选择对象。"));
        return;
    }

    struct GeometryRecord
    {
        std::string json;
        std::string type;
        double length;
    };
    struct AnnotationRecord
    {
        std::string text;
        double measurement;
    };

    std::vector<GeometryRecord> geometries;
    std::vector<AnnotationRecord> annotations;
    long count = 0;
    crxedSSLength(ss, &count);
    MyCaxaBridgeTrace(_T("CmdReadSelectedGeometry: selection count=%ld"), count);
    for (long i = 0; i < count; ++i)
    {
        crx_name ent = {};
        if (crxedSSName(ss, i, ent) != RTNORM)
        {
            MyCaxaBridgeTrace(_T("CmdReadSelectedGeometry: crxedSSName failed index=%ld"), i);
            continue;
        }
        CRxDbObjectId objectId;
        const CDraft::ErrorStatus objectIdStatus = crxdbGetObjectId(objectId, ent);
        if (objectIdStatus != CDraft::eOk)
        {
            MyCaxaBridgeTrace(_T("CmdReadSelectedGeometry: crxdbGetObjectId failed index=%ld status=%d"), i, (int)objectIdStatus);
            continue;
        }
        CRxDbEntity* pEnt = nullptr;
        const CDraft::ErrorStatus openStatus = crxdbOpenCRxDbEntity(pEnt, objectId, CRxDb::kForRead);
        if (openStatus != CDraft::eOk || !pEnt)
        {
            MyCaxaBridgeTrace(_T("CmdReadSelectedGeometry: open entity failed index=%ld status=%d"), i, (int)openStatus);
            continue;
        }

        TCHAR handleBuf[64] = {};
        objectId.handle().getIntoAsciiBuffer(handleBuf);
        std::string handle;
#ifdef UNICODE
        for (const TCHAR* p = handleBuf; *p; ++p) handle.push_back((char)*p);
#else
        handle = handleBuf;
#endif

        if (CRxDbLine* line = CRxDbLine::cast(pEnt))
        {
            const CRxGePoint3d start = line->startPoint();
            const CRxGePoint3d end = line->endPoint();
            const double length = GeometryDistance(start, end);
            GeometryRecord record;
            record.type = "line";
            record.length = length;
            record.json = "{\"id\":\"" + GeometryJsonEscape(handle) + "\",\"type\":\"line\",\"length\":"
                + GeometryNumber(length) + ",\"start\":" + GeometryPoint(start)
                + ",\"end\":" + GeometryPoint(end);
            geometries.push_back(record);
        }
        else if (CRxDbArc* arc = CRxDbArc::cast(pEnt))
        {
            const double startAngle = arc->startAngle();
            const double endAngle = arc->endAngle();
            double sweep = endAngle - startAngle;
            while (sweep < 0.0) sweep += 2.0 * 3.14159265358979323846;
            const double radius = arc->radius();
            const double length = fabs(sweep) * radius;
            GeometryRecord record;
            record.type = "arc";
            record.length = length;
            record.json = "{\"id\":\"" + GeometryJsonEscape(handle) + "\",\"type\":\"arc\",\"length\":"
                + GeometryNumber(length) + ",\"radius\":" + GeometryNumber(radius)
                + ",\"center\":" + GeometryPoint(arc->center()) + ",\"startAngle\":" + GeometryNumber(startAngle)
                + ",\"endAngle\":" + GeometryNumber(endAngle);
            geometries.push_back(record);
        }
        else if (CRxDbDimension* dimension = CRxDbDimension::cast(pEnt))
        {
            double measurement = 0.0;
            dimension->measurement(measurement);
            AnnotationRecord record;
            record.measurement = measurement;
            record.text = GeometryWideToUtf8(dimension->dimensionText());
            if (record.text.empty()) record.text = GeometryNumber(measurement);
            annotations.push_back(record);
        }
        else
        {
            MyCaxaBridgeTrace(_T("CmdReadSelectedGeometry: unsupported entity index=%ld handle=%s"), i, handleBuf);
        }
        pEnt->close();
    }
    crxedSSFree(ss);

    // 用标注的测量值匹配线条；未匹配时按选择顺序兜底，支持一次选择多条线和多条标注。
    std::vector<bool> used(annotations.size(), false);
    std::string json = "GEOMETRY_JSON:{\"items\":[";
    for (size_t i = 0; i < geometries.size(); ++i)
    {
        std::string item = geometries[i].json;
        size_t matched = annotations.size();
        double bestDelta = 1e100;
        for (size_t j = 0; j < annotations.size(); ++j)
        {
            if (used[j]) continue;
            const double delta = fabs(annotations[j].measurement - geometries[i].length);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                matched = j;
            }
        }
        if (matched < annotations.size() && (bestDelta <= 0.01 || annotations.size() == geometries.size()))
        {
            used[matched] = true;
            item += ",\"annotation\":\"" + GeometryJsonEscape(annotations[matched].text) + "\"";
        }
        item += "}";
        if (i > 0) json += ",";
        json += item;
    }
    json += "],\"count\":" + std::to_string(geometries.size())
        + ",\"annotationCount\":" + std::to_string(annotations.size()) + "}";
    MyCaxaBridgeTrace(
        _T("CmdReadSelectedGeometry: completed geometries=%u annotations=%u jsonChars=%u"),
        (unsigned)geometries.size(),
        (unsigned)annotations.size(),
        (unsigned)json.size());
    const std::wstring wideJson = GeometryUtf8ToWide(json);
    MyCaxaCmdMsg(_T("\n%s"), wideJson.c_str());
}
