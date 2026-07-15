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

// 对圆创建：直径标注 + 到图形左下角的 X 距离、Y 距离（旋转标注）
static void AutoDimDimCircle(CRxDbCircle* pCircle, const CRxGePoint3d& corner, const CRxDbObjectId& layerId)
{
	const CRxGePoint3d c = pCircle->center();
	const double r = pCircle->radius();
	if (r < 1e-6)
		return;

	// 直径标注的弦端点朝远离 corner 的象限方向（让标注文字位于外侧）
	double ax = 1.0, ay = 1.0;
	if (c.x < corner.x)  ax = -1.0;
	if (c.y < corner.y)  ay = -1.0;
	double ang = atan2(ay, ax);
	if (ang < 0) ang += 2.0 * M_PI;

	const CRxGePoint3d chordPt (c.x + r * cos(ang), c.y + r * sin(ang), 0.0);
	const CRxGePoint3d chordFar(c.x - r * cos(ang), c.y - r * sin(ang), 0.0);

	CRxDbDiametricDimension* pDim = new CRxDbDiametricDimension(
		chordPt, chordFar, kCircleLeaderLen, NULL, CRxDbObjectId::kNull);
	pDim->setLayer(layerId);
	AutoDimAppendToModelSpace(pDim);

	// X 距离：水平旋转标注 (rotation=0)，两条尺寸界线分别为 corner 和圆心
	const CRxGePoint3d xDimLinePt(corner.x, corner.y - kCornerDimOffset, 0.0);
	CRxDbRotatedDimension* pDimX = new CRxDbRotatedDimension(
		0.0, corner, c, xDimLinePt, NULL, CRxDbObjectId::kNull);
	pDimX->setLayer(layerId);
	AutoDimAppendToModelSpace(pDimX);

	// Y 距离：垂直旋转标注 (rotation=π/2)，两条尺寸界线分别为 corner 和圆心
	const CRxGePoint3d yDimLinePt(corner.x - kCornerDimOffset, corner.y, 0.0);
	CRxDbRotatedDimension* pDimY = new CRxDbRotatedDimension(
		M_PI / 2.0, corner, c, yDimLinePt, NULL, CRxDbObjectId::kNull);
	pDimY->setLayer(layerId);
	AutoDimAppendToModelSpace(pDimY);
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
			AutoDimDimCircle(pCircle, corner, layerId);
			++circleCount;
		}
		else
		{
			++skipCount;
		}
		pEnt->close();
	}

	crxedSSFree(ss);

	MyCaxaCmdMsg(
		_T("\n自动标注完成：直线 %d 个，圆 %d 个（直径+到左下角距离），跳过 %d 个未支持的实体。"),
		lineCount, circleCount, skipCount);
}