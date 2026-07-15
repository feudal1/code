// AutoDimension.cpp - 自动标注：直线标长度；圆标直径 + 到图形左下角的距离

#include "stdafx.h"
#include "MyCaxaCommands.h"
#include "MyCaxaSelection.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "crxdb.h"
#include "dbapserv.h"
#include "dbents.h"
#include "dbpl.h"
#include "dbdim.h"
#include "dbsymtb.h"
#include <vector>
#include <cmath>
#include <algorithm>

#ifndef M_PI
#define M_PI 3.14159265358979323846
#endif

static const TCHAR* kAutoDimLayerName = _T("auto_dims");
static const double kDimOffset        = 10.0; // 直线对齐标注的尺寸线偏移（垂直于直线方向）
static const double kCircleLeaderLen  = 14.0; // 圆直径标注引线长度
static const double kCornerDimOffset  = 25.0; // 圆到左下角的 X/Y 尺寸线偏移距离
static const double kDimEps           = 1e-3; // 直径/坐标相等容差
static const CAXA::UInt16 kGreenColor = 3;    // 绿色（标准 ACI 索引 3）

// 给尺寸实体统一设置图层与绿色，保证所有自动标注显色一致
static void AutoDimApplyStyle(CRxDbDimension* pDim, const CRxDbObjectId& layerId)
{
	pDim->setLayer(layerId);
	pDim->setColorIndex(kGreenColor);
}

static CRxDbDatabase* AutoDimGetDb()
{
	CRxDbHostApplicationServices* host = crxdbHostApplicationServices();
	return host ? host->workingDatabase() : nullptr;
}

static bool AutoDimAppendToModelSpace(CRxDbEntity* pEnt)
{
	CRxDbDatabase* db = AutoDimGetDb();
	if (!db)
	{
		delete pEnt;
		return false;
	}

	CRxDbBlockTable* pBlockTable = nullptr;
	if (db->getSymbolTable(pBlockTable, CRxDb::kForRead) != CDraft::eOk)
	{
		delete pEnt;
		return false;
	}

	CRxDbBlockTableRecord* pSpace = nullptr;
	if (pBlockTable->getAt(CRXDB_MODEL_SPACE, pSpace, CRxDb::kForWrite) != CDraft::eOk)
	{
		pBlockTable->close();
		delete pEnt;
		return false;
	}

	CRxDbObjectId newId;
	pSpace->appendAcDbEntity(newId, pEnt);
	pSpace->close();
	pBlockTable->close();
	pEnt->close();
	return true;
}

static bool AutoDimResolveLayer(CRxDbObjectId& layerId)
{
	CRxDbDatabase* db = AutoDimGetDb();
	if (!db)
		return false;

	CRxDbLayerTable* pLayerTbl = nullptr;
	if (db->getLayerTable(pLayerTbl, CRxDb::kForRead) != CDraft::eOk)
		return false;

	if (pLayerTbl->has(kAutoDimLayerName))
	{
		pLayerTbl->getAt(kAutoDimLayerName, layerId);
		pLayerTbl->close();
		return true;
	}
	pLayerTbl->close();

	if (db->getLayerTable(pLayerTbl, CRxDb::kForWrite) != CDraft::eOk)
		return false;

	CRxDbLayerTableRecord* pRec = new CRxDbLayerTableRecord();
	pRec->setName(kAutoDimLayerName);
	if (pLayerTbl->add(layerId, pRec) != CDraft::eOk)
	{
		delete pRec;
		pLayerTbl->close();
		return false;
	}
	pRec->close();
	pLayerTbl->close();
	return true;
}

static int PromptUserSelection(const TCHAR* prompt, crx_name ss)
{
	int rt = crxedSSGet(NULL, NULL, NULL, NULL, ss);
	if (rt != RTNORM)
		rt = crxedSSGet(_T("_I"), NULL, NULL, NULL, ss);
	if (rt != RTNORM && prompt)
		rt = crxedSSGet(prompt, NULL, NULL, NULL, ss);
	return rt;
}

// 收集图元几何采样点（用于整体 AABB 左下角计算）
static void AutoDimCollectGeomPoints(CRxDbEntity* pEnt, std::vector<CRxGePoint3d>& out)
{
	if (!pEnt)
		return;

	if (CRxDbLine* pLine = CRxDbLine::cast(pEnt))
	{
		out.push_back(pLine->startPoint());
		out.push_back(pLine->endPoint());
		return;
	}
	if (CRxDbCircle* pCircle = CRxDbCircle::cast(pEnt))
	{
		const CRxGePoint3d c = pCircle->center();
		const double r = pCircle->radius();
		out.push_back(c);
		out.push_back(CRxGePoint3d(c.x - r, c.y, c.z));
		out.push_back(CRxGePoint3d(c.x + r, c.y, c.z));
		out.push_back(CRxGePoint3d(c.x, c.y - r, c.z));
		out.push_back(CRxGePoint3d(c.x, c.y + r, c.z));
		return;
	}
	if (CRxDbArc* pArc = CRxDbArc::cast(pEnt))
	{
		const CRxGePoint3d c = pArc->center();
		const double r = pArc->radius();
		const double sa = pArc->startAngle();
		const double ea = pArc->endAngle();
		out.push_back(CRxGePoint3d(c.x + r * cos(sa), c.y + r * sin(sa), c.z));
		out.push_back(CRxGePoint3d(c.x + r * cos(ea), c.y + r * sin(ea), c.z));
		const double midA = (sa + ea) * 0.5;
		out.push_back(CRxGePoint3d(c.x + r * cos(midA), c.y + r * sin(midA), c.z));
		return;
	}
	if (CRxDbPolyline* pPoly = CRxDbPolyline::cast(pEnt))
	{
		const unsigned int nVerts = pPoly->numVerts();
		for (unsigned int i = 0; i < nVerts; ++i)
		{
			CRxGePoint2d pt;
			if (pPoly->getPointAt(i, pt) == CDraft::eOk)
				out.push_back(CRxGePoint3d(pt.x, pt.y, 0.0));
		}
		return;
	}
}

// 计算所有选中图元整体 AABB 的左下角
static bool AutoDimComputeCorner(crx_name ss, long length, CRxGePoint3d& outCorner)
{
	bool first = true;
	double minX = 0.0, minY = 0.0;

	for (long i = 0; i < length; ++i)
	{
		crx_name ent;
		if (crxedSSName(ss, i, ent) != RTNORM)
			continue;

		CRxDbObjectId objId;
		if (crxdbGetObjectId(objId, ent) != CDraft::eOk)
			continue;

		CRxDbEntity* pEnt = nullptr;
		if (crxdbOpenCRxDbEntity(pEnt, objId, CRxDb::kForRead) != CDraft::eOk)
			continue;

		std::vector<CRxGePoint3d> pts;
		AutoDimCollectGeomPoints(pEnt, pts);
		pEnt->close();

		for (size_t k = 0; k < pts.size(); ++k)
		{
			if (first)
			{
				minX = pts[k].x;
				minY = pts[k].y;
				first = false;
			}
			else
			{
				if (pts[k].x < minX) minX = pts[k].x;
				if (pts[k].y < minY) minY = pts[k].y;
			}
		}
	}

	if (first)
		return false;
	outCorner = CRxGePoint3d(minX, minY, 0.0);
	return true;
}

// 对直线创建对齐标注（标注实际长度）
static void AutoDimDimLineLength(CRxDbLine* pLine, const CRxDbObjectId& layerId)
{
	const CRxGePoint3d s = pLine->startPoint();
	const CRxGePoint3d e = pLine->endPoint();

	const double dx = e.x - s.x;
	const double dy = e.y - s.y;
	const double len = sqrt(dx * dx + dy * dy);
	if (len < 1e-6)
		return;

	// 尺寸线沿直线中点向法线方向偏移 kDimOffset
	const double nx = -dy / len;
	const double ny =  dx / len;
	const double mx = s.x + dx * 0.5;
	const double my = s.y + dy * 0.5;
	const CRxGePoint3d dimLinePt(mx + nx * kDimOffset, my + ny * kDimOffset, 0.0);

	CRxDbAlignedDimension* pDim =
		new CRxDbAlignedDimension(s, e, dimLinePt, NULL, CRxDbObjectId::kNull);
	AutoDimApplyStyle(pDim, layerId);
	AutoDimAppendToModelSpace(pDim);
}

// 圆直径标注（保留原来朝远离 corner 象限方向放置文字）
// textOverride 非空时直接覆盖标注文字（例如同心螺纹孔场景下改为 M6）
static void AutoDimDimCircleDiameter(const CRxGePoint3d& c, double r, const CRxGePoint3d& corner,
	const CRxDbObjectId& layerId, const TCHAR* textOverride)
{
	if (r < 1e-6)
		return;

	double ax = 1.0, ay = 1.0;
	if (c.x < corner.x)  ax = -1.0;
	if (c.y < corner.y)  ay = -1.0;
	double ang = atan2(ay, ax);
	if (ang < 0) ang += 2.0 * M_PI;

	const CRxGePoint3d chordPt (c.x + r * cos(ang), c.y + r * sin(ang), 0.0);
	const CRxGePoint3d chordFar(c.x - r * cos(ang), c.y - r * sin(ang), 0.0);

	CRxDbDiametricDimension* pDim = new CRxDbDiametricDimension(
		chordPt, chordFar, kCircleLeaderLen, textOverride, CRxDbObjectId::kNull);
	AutoDimApplyStyle(pDim, layerId);
	AutoDimAppendToModelSpace(pDim);
}

// 给定点到图形左下角的 X / Y 旋转标注
static void AutoDimDimPointToCorner(const CRxGePoint3d& c, const CRxGePoint3d& corner, const CRxDbObjectId& layerId)
{
	const CRxGePoint3d xDimLinePt(corner.x, corner.y - kCornerDimOffset, 0.0);
	CRxDbRotatedDimension* pDimX = new CRxDbRotatedDimension(
		0.0, corner, c, xDimLinePt, NULL, CRxDbObjectId::kNull);
	AutoDimApplyStyle(pDimX, layerId);
	AutoDimAppendToModelSpace(pDimX);

	const CRxGePoint3d yDimLinePt(corner.x - kCornerDimOffset, corner.y, 0.0);
	CRxDbRotatedDimension* pDimY = new CRxDbRotatedDimension(
		M_PI / 2.0, corner, c, yDimLinePt, NULL, CRxDbObjectId::kNull);
	AutoDimApplyStyle(pDimY, layerId);
	AutoDimAppendToModelSpace(pDimY);
}

// 同 Y 坐标两点间标注水平距离（尺寸线在两点中点下方）
static void AutoDimDimXBetween(const CRxGePoint3d& p1, const CRxGePoint3d& p2, const CRxDbObjectId& layerId)
{
	const double mx = (p1.x + p2.x) * 0.5;
	const double my = (p1.y + p2.y) * 0.5;
	const CRxGePoint3d dimLinePt(mx, my - kCornerDimOffset, 0.0);
	CRxDbRotatedDimension* pDim = new CRxDbRotatedDimension(
		0.0, p1, p2, dimLinePt, NULL, CRxDbObjectId::kNull);
	AutoDimApplyStyle(pDim, layerId);
	AutoDimAppendToModelSpace(pDim);
}

// 同 X 坐标两点间标注垂直距离（尺寸线在两点中点左侧）
static void AutoDimDimYBetween(const CRxGePoint3d& p1, const CRxGePoint3d& p2, const CRxDbObjectId& layerId)
{
	const double mx = (p1.x + p2.x) * 0.5;
	const double my = (p1.y + p2.y) * 0.5;
	const CRxGePoint3d dimLinePt(mx - kCornerDimOffset, my, 0.0);
	CRxDbRotatedDimension* pDim = new CRxDbRotatedDimension(
		M_PI / 2.0, p1, p2, dimLinePt, NULL, CRxDbObjectId::kNull);
	AutoDimApplyStyle(pDim, layerId);
	AutoDimAppendToModelSpace(pDim);
}

// 圆信息（用于按直径分组与定位标注）
struct CircleRec
{
	CRxGePoint3d center;
	double radius;
};

// 在同一组内对同一坐标轴对齐的圆只标"相邻一次"，避免重复
// sameYRow=true：按 Y 相同分簇（横排），在 X 方向标相邻；
// sameYRow=false：按 X 相同分簇（竖列），在 Y 方向标相邻。
static void AutoDimDimAdjacentAligned(const std::vector<CircleRec>& circles,
	const std::vector<size_t>& g, bool sameYRow, const CRxDbObjectId& layerId)
{
	std::vector<size_t> idx = g;
	std::sort(idx.begin(), idx.end(), [&](size_t a, size_t b) -> bool
	{
		const CRxGePoint3d& pa = circles[a].center;
		const CRxGePoint3d& pb = circles[b].center;
		if (sameYRow)
		{
			if (fabs(pa.y - pb.y) > kDimEps) return pa.y < pb.y;
			return pa.x < pb.x;
		}
		else
		{
			if (fabs(pa.x - pb.x) > kDimEps) return pa.x < pb.x;
			return pa.y < pb.y;
		}
	});

	size_t seg = 0;
	while (seg < idx.size())
	{
		size_t nxt = seg + 1;
		while (nxt < idx.size())
		{
			const CRxGePoint3d& pc = circles[idx[nxt - 1]].center;
			const CRxGePoint3d& pn = circles[idx[nxt]].center;
			if (sameYRow)
			{
				if (fabs(pc.y - pn.y) > kDimEps) break;
			}
			else
			{
				if (fabs(pc.x - pn.x) > kDimEps) break;
			}
			++nxt;
		}
		// 段 [seg, nxt) 内为同一行/列，仅对相邻对标注一次
		for (size_t k = seg; k + 1 < nxt; ++k)
		{
			const CRxGePoint3d& qa = circles[idx[k]].center;
			const CRxGePoint3d& qb = circles[idx[k + 1]].center;
			if (sameYRow)
				AutoDimDimXBetween(qa, qb, layerId);
			else
				AutoDimDimYBetween(qa, qb, layerId);
		}
		seg = nxt;
	}
}

// 圆弧信息（仅用于同小圆同心判断螺纹孔，不参与尺寸标注）
struct ArcRec
{
	CRxGePoint3d center;
	double radius;
};

// 螺纹公称直径 vs 同心小圆（底孔）直径对照表
// 当外圆弧（牙顶/公称直径）与同心小圆（底孔/小径）匹配下表时，
// 把小圆的 ⌀ 直径标注改写为公称螺纹代号（如 ⌀5 与 ⌀6 圆弧同心 → 标 M6）。
struct ThreadMinorPair
{
	double majorDia; // 外圆弧直径（螺纹公称直径）
	double minorDia; // 同心小圆直径（底孔小径）
	const TCHAR* label;
};
static const ThreadMinorPair kThreadPairs[] =
{
	{  3.0,  2.5, _T("M3")  },
	{  4.0,  3.3, _T("M4")  },
	{  5.0,  4.2, _T("M5")  },
	{  6.0,  5.0, _T("M6")  },
	{  8.0,  6.8, _T("M8")  },
	{ 10.0,  8.5, _T("M10") },
	{ 12.0, 10.2, _T("M12") },
};
static const double kThreadDiaEps    = 0.1; // 直径相符容差（mm）
static const double kConcentricEps   = 1e-2; // 同心圆心容差（mm）

// 在 arcs 中查找与指定圆同心、且 (major, minor) 直径匹配某螺纹对的圆弧。
// 命中则返回对应代号字符串指针；否则返回 NULL。
static const TCHAR* AutoDimFindThreadLabel(const CRxGePoint3d& circleCenter, double circleDia,
	const std::vector<ArcRec>& arcs)
{
	for (size_t i = 0; i < arcs.size(); ++i)
	{
		const double dx = arcs[i].center.x - circleCenter.x;
		const double dy = arcs[i].center.y - circleCenter.y;
		if (sqrt(dx * dx + dy * dy) > kConcentricEps)
			continue;
		const double arcDia = arcs[i].radius * 2.0;
		for (size_t p = 0; p < sizeof(kThreadPairs) / sizeof(kThreadPairs[0]); ++p)
		{
			if (fabs(arcDia    - kThreadPairs[p].majorDia) < kThreadDiaEps &&
				fabs(circleDia - kThreadPairs[p].minorDia) < kThreadDiaEps)
			{
				return kThreadPairs[p].label;
			}
		}
	}
	return NULL;
}

void CmdAutoDimension()
{
	MyCaxaMarkCommandEntered();
	MyCaxaBridgeTrace(_T("CmdAutoDimension 已进入 thread=%u"), GetCurrentThreadId());

	if (!AutoDimGetDb())
	{
		MyCaxaCmdMsg(_T("\n当前无可用图纸数据库，请先打开或激活一张图纸。"));
		return;
	}

	CRxDbObjectId layerId;
	if (!AutoDimResolveLayer(layerId))
	{
		MyCaxaCmdMsg(_T("\n无法获取或创建图层 [%s]。"), kAutoDimLayerName);
		return;
	}

	crx_name ss;
	const int rt = MyCaxaHasBridgeSelectionHandles()
		? MyCaxaAcquireUserSelection(_T("\n选择要自动标注的零件（直线/圆）: "), ss)
		: PromptUserSelection(_T("\n选择要自动标注的零件（直线/圆）: "), ss);

	if (rt != RTNORM)
	{
		MyCaxaCmdMsg(_T("\n未选择对象。"));
		return;
	}

	long length = 0;
	crxedSSLength(ss, &length);

	CRxGePoint3d corner;
	if (!AutoDimComputeCorner(ss, length, corner))
	{
		crxedSSFree(ss);
		MyCaxaCmdMsg(_T("\n无法从选区计算图形左下角（选区内无可识别图元）。"));
		return;
	}

	int lineCount = 0, circleCount = 0, skipCount = 0;
	std::vector<CircleRec> circles;
	std::vector<ArcRec>    arcs;

	for (long i = 0; i < length; ++i)
	{
		crx_name ent;
		if (crxedSSName(ss, i, ent) != RTNORM)
			continue;

		CRxDbObjectId objId;
		if (crxdbGetObjectId(objId, ent) != CDraft::eOk)
			continue;

		CRxDbEntity* pEnt = nullptr;
		if (crxdbOpenCRxDbEntity(pEnt, objId, CRxDb::kForRead) != CDraft::eOk)
			continue;

		if (CRxDbLine* pLine = CRxDbLine::cast(pEnt))
		{
			AutoDimDimLineLength(pLine, layerId);
			++lineCount;
		}
		else if (CRxDbCircle* pCircle = CRxDbCircle::cast(pEnt))
		{
			// 圆先登记，待与 arcs 匹配后再行标注（可能改写为 M 系列）
			CircleRec rec;
			rec.center = pCircle->center();
			rec.radius = pCircle->radius();
			circles.push_back(rec);
			++circleCount;
		}
		else if (CRxDbArc* pArc = CRxDbArc::cast(pEnt))
		{
			// 圆弧不单独标注直径；仅用于"同心大圆弧 + 小圆"的螺纹识别
			ArcRec arec;
			arec.center = pArc->center();
			arec.radius = pArc->radius();
			arcs.push_back(arec);
		}
		else
		{
			++skipCount;
		}
		pEnt->close();
	}

	crxedSSFree(ss);

	// 对每个圆尝试匹配同心外圆弧：命中螺纹对照表则改写标注（如 ⌀5 同心 ⌀6 圆弧 → M6）
	for (size_t i = 0; i < circles.size(); ++i)
	{
		const double circleDia = circles[i].radius * 2.0;
		const TCHAR* threadLabel = AutoDimFindThreadLabel(circles[i].center, circleDia, arcs);
		AutoDimDimCircleDiameter(circles[i].center, circles[i].radius, corner, layerId, threadLabel);
	}

	// 按直径分组：同直径的圆成一组
	const size_t n = circles.size();
	std::vector<bool> visited(n, false);
	std::vector<std::vector<size_t> > groups;
	for (size_t i = 0; i < n; ++i)
	{
		if (visited[i])
			continue;
		std::vector<size_t> g;
		g.push_back(i);
		visited[i] = true;
		const double di = circles[i].radius * 2.0;
		for (size_t j = i + 1; j < n; ++j)
		{
			if (visited[j])
				continue;
			const double dj = circles[j].radius * 2.0;
			if (fabs(di - dj) < kDimEps)
			{
				g.push_back(j);
				visited[j] = true;
			}
		}
		groups.push_back(g);
	}

	for (size_t gi = 0; gi < groups.size(); ++gi)
	{
		const std::vector<size_t>& g = groups[gi];

		// 找同直径组内最左下角的圆（最小 x，平局最小 y）
		size_t anchorIdx = 0;
		for (size_t k = 1; k < g.size(); ++k)
		{
			const CRxGePoint3d& a = circles[g[anchorIdx]].center;
			const CRxGePoint3d& b = circles[g[k]].center;
			if (b.x < a.x - kDimEps ||
				(fabs(b.x - a.x) <= kDimEps && b.y < a.y - kDimEps))
				anchorIdx = k;
		}

		// 只有最左下角的圆标注到图形左下角角点；其余圆相互之间标注
		AutoDimDimPointToCorner(circles[g[anchorIdx]].center, corner, layerId);

		// 同 Y（横排）：相邻一对只标一次 X 距离
		AutoDimDimAdjacentAligned(circles, g, true, layerId);
		// 同 X（竖列）：相邻一对只标一次 Y 距离
		AutoDimDimAdjacentAligned(circles, g, false, layerId);
	}

	MyCaxaCmdMsg(
		_T("\n自动标注完成：直线 %d 个，圆 %d 个（直径+定位），跳过 %d 个未支持的实体。"),
		lineCount, circleCount, skipCount);
}