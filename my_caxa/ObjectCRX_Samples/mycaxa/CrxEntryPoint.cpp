// CrxEntryPoint.cpp : MyCaxa CRX application entry point

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "crxcmd.h"
#include "cdscodes.h"
#include "crxdb.h"
#include "dbapserv.h"
#include "dbents.h"
#include "dbsymtb.h"
#include "CaxaCommandBridge.h"
#include "MyCaxaCommands.h"
#include "MyCaxaSelection.h"
#include <vector>

static const TCHAR* kCenterLayerNames[] = {
	_T("中心线层"),
	_T("中心线"),
	_T("CENTER"),
	_T("Center"),
	nullptr
};

static int PromptUserSelection(const TCHAR* prompt, crx_name ss)
{
	int rt = crxedSSGet(NULL, NULL, NULL, NULL, ss);
	if (rt != RTNORM)
		rt = crxedSSGet(_T("_I"), NULL, NULL, NULL, ss);
	if (rt != RTNORM && prompt)
		rt = crxedSSGet(prompt, NULL, NULL, NULL, ss);
	return rt;
}

static const TCHAR* kCenterLinetypeNames[] = {
	_T("CENTER"),
	_T("CENTER2"),
	_T("CENTERLINE"),
	_T("中心线"),
	nullptr
};

static const TCHAR* kDashedLinetypeNames[] = {
	_T("DASHED"),
	_T("DASHED2"),
	_T("DASHEDX2"),
	_T("HIDDEN"),
	_T("HIDDEN2"),
	_T("HIDDENX2"),
	_T("DASHDOT"),
	_T("DASHDOT2"),
	_T("DASHDOTX2"),
	_T("DOT"),
	_T("DOT2"),
	_T("DOTX2"),
	_T("PHANTOM"),
	_T("PHANTOM2"),
	_T("PHANTOMX2"),
	_T("虚线"),
	nullptr
};

static const TCHAR* kDefaultCenterLayerName = _T("中心线层");

static bool ResolveCenterLayerId(CRxDbObjectId& layerId, const TCHAR*& outName)
{
	CRxDbDatabase* db = crxdbHostApplicationServices()->workingDatabase();
	if (!db)
		return false;

	CRxDbLayerTable* pLayerTbl = nullptr;
	if (db->getLayerTable(pLayerTbl, CRxDb::kForRead) != CDraft::eOk)
		return false;

	for (int i = 0; kCenterLayerNames[i]; ++i)
	{
		if (pLayerTbl->has(kCenterLayerNames[i]))
		{
			pLayerTbl->getAt(kCenterLayerNames[i], layerId);
			outName = kCenterLayerNames[i];
			pLayerTbl->close();
			return true;
		}
	}
	pLayerTbl->close();

	if (db->getLayerTable(pLayerTbl, CRxDb::kForWrite) != CDraft::eOk)
		return false;

	CRxDbLayerTableRecord* pLayerRec = new CRxDbLayerTableRecord();
	pLayerRec->setName(kDefaultCenterLayerName);

	CRxDbLinetypeTable* pLtTbl = nullptr;
	if (db->getLinetypeTable(pLtTbl, CRxDb::kForRead) == CDraft::eOk)
	{
		CRxDbObjectId ltId;
		for (int i = 0; kCenterLinetypeNames[i]; ++i)
		{
			if (pLtTbl->has(kCenterLinetypeNames[i]))
			{
				pLtTbl->getAt(kCenterLinetypeNames[i], ltId);
				pLayerRec->setLinetypeObjectId(ltId);
				break;
			}
		}
		pLtTbl->close();
	}

	if (pLayerTbl->add(layerId, pLayerRec) != CDraft::eOk)
	{
		delete pLayerRec;
		pLayerTbl->close();
		return false;
	}

	pLayerRec->close();
	pLayerTbl->close();
	outName = kDefaultCenterLayerName;
	return true;
}

static bool AppendLineToModelSpace(
	const CRxGePoint3d& ptStart,
	const CRxGePoint3d& ptEnd,
	const CRxDbObjectId& layerId)
{
	if (ptStart.distanceTo(ptEnd) < 1e-6)
		return false;

	CRxDbLine* pLine = new CRxDbLine(ptStart, ptEnd);
	pLine->setLayer(layerId);
	pLine->setColorIndex(CRxCm::kACIByLayer);

	CRxDbDatabase* db = crxdbHostApplicationServices()->workingDatabase();
	CRxDbBlockTable* pBlockTable = nullptr;
	if (db->getSymbolTable(pBlockTable, CRxDb::kForRead) != CDraft::eOk)
	{
		delete pLine;
		return false;
	}

	CRxDbBlockTableRecord* pSpace = nullptr;
	if (pBlockTable->getAt(CRXDB_MODEL_SPACE, pSpace, CRxDb::kForWrite) != CDraft::eOk)
	{
		pBlockTable->close();
		delete pLine;
		return false;
	}

	CRxDbObjectId newId;
	pSpace->appendAcDbEntity(newId, pLine);

	pSpace->close();
	pBlockTable->close();
	pLine->close();
	return true;
}

static bool DrawCenterLinesOnCircle(CRxDbCircle* pCircle, const CRxDbObjectId& layerId)
{
	if (!pCircle)
		return false;

	const CRxGePoint3d c = pCircle->center();
	const double r = pCircle->radius();
	if (r < 1e-6)
		return false;

	const double ext = r * 1.2;
	CRxGeVector3d ax = CRxGeVector3d::kXAxis;
	CRxGeVector3d ay = CRxGeVector3d::kYAxis;

	const bool ok1 = AppendLineToModelSpace(c - ax * ext, c + ax * ext, layerId);
	const bool ok2 = AppendLineToModelSpace(c - ay * ext, c + ay * ext, layerId);
	return ok1 || ok2;
}

static bool DrawCenterLineOnCircleEntity(const crx_name ent, const CRxDbObjectId& layerId)
{
	CRxDbObjectId objId;
	if (crxdbGetObjectId(objId, ent) != CDraft::eOk)
		return false;

	CRxDbEntity* pEnt = nullptr;
	if (crxdbOpenCRxDbEntity(pEnt, objId, CRxDb::kForRead) != CDraft::eOk)
		return false;

	CRxDbCircle* pCircle = CRxDbCircle::cast(pEnt);
	const bool ok = pCircle ? DrawCenterLinesOnCircle(pCircle, layerId) : false;

	pEnt->close();
	return ok;
}

static bool IsDashedLinetype(CRxDbEntity* pEnt)
{
	if (!pEnt)
		return false;

	CRxDbObjectId ltId = pEnt->linetypeId();
	if (ltId.isNull())
		return false;

	CRxDbLinetypeTableRecord* pLtRec = nullptr;
	if (crxdbOpenObject(pLtRec, ltId, CRxDb::kForRead) != CDraft::eOk)
		return false;

	CxCHAR* pName = nullptr;
	bool isDashed = false;
	if (pLtRec->getName(pName) == CDraft::eOk && pName)
	{
		for (int i = 0; kDashedLinetypeNames[i]; ++i)
		{
			if (_tcscmp(pName, kDashedLinetypeNames[i]) == 0)
			{
				isDashed = true;
				break;
			}
		}
	}

	pLtRec->close();
	return isDashed;
}

void CmdCrossCenter()
{
	MyCaxaMarkCommandEntered();
	MyCaxaBridgeTrace(_T("CmdCrossCenter 已进入 thread=%u"), GetCurrentThreadId());

	CRxDbObjectId layerId;
	const TCHAR* layerName = nullptr;
	if (!ResolveCenterLayerId(layerId, layerName))
	{
		MyCaxaCmdMsg(_T("\n无法获取或创建中心线图层。"));
		return;
	}

	crx_name ss;
	const int rt = MyCaxaHasBridgeSelectionHandles()
		? MyCaxaAcquireUserSelection(_T("\n选择要画中心线的圆: "), ss)
		: PromptUserSelection(_T("\n选择要画中心线的圆: "), ss);

	if (rt != RTNORM)
	{
		MyCaxaCmdMsg(_T("\n未选择对象。"));
		return;
	}

	long length = 0;
	crxedSSLength(ss, &length);

	int count = 0;
	for (long i = 0; i < length; ++i)
	{
		crx_name ent;
		crxedSSName(ss, i, ent);

		if (DrawCenterLineOnCircleEntity(ent, layerId))
			++count;
	}

	crxedSSFree(ss);
	MyCaxaCmdMsg(
		_T("\n已在图层 [%s] 为 %d 个圆绘制中心线（共选 %ld 个对象，非圆已跳过）。"),
		layerName,
		count,
		length);
}

void CmdDeleteDashed()
{
	MyCaxaMarkCommandEntered();
	MyCaxaBridgeTrace(_T("CmdDeleteDashed 已进入 thread=%u"), GetCurrentThreadId());

	crx_name ss;
	const int rt = MyCaxaHasBridgeSelectionHandles()
		? MyCaxaAcquireUserSelection(_T("\n选择要删除虚线实体的对象: "), ss)
		: PromptUserSelection(_T("\n选择要删除虚线实体的对象: "), ss);

	if (rt != RTNORM)
	{
		MyCaxaCmdMsg(_T("\n未选择对象。"));
		return;
	}

	long length = 0;
	crxedSSLength(ss, &length);

	std::vector<CRxDbObjectId> dashedEntities;
	dashedEntities.reserve((size_t)length);

	for (long i = 0; i < length; ++i)
	{
		crx_name ent;
		crxedSSName(ss, i, ent);

		CRxDbObjectId objId;
		if (crxdbGetObjectId(objId, ent) != CDraft::eOk)
			continue;

		CRxDbEntity* pEnt = nullptr;
		if (crxdbOpenCRxDbEntity(pEnt, objId, CRxDb::kForRead) != CDraft::eOk)
			continue;

		if (IsDashedLinetype(pEnt))
			dashedEntities.push_back(objId);

		pEnt->close();
	}

	crxedSSFree(ss);

	if (dashedEntities.empty())
	{
		MyCaxaCmdMsg(_T("\n选中的对象中没有虚线实体（共选 %ld 个对象）。"), length);
		return;
	}

	int deleted = 0;
	for (size_t i = 0; i < dashedEntities.size(); ++i)
	{
		CRxDbEntity* pEnt = nullptr;
		if (crxdbOpenCRxDbEntity(pEnt, dashedEntities[i], CRxDb::kForWrite) == CDraft::eOk)
		{
			if (pEnt->erase() == CDraft::eOk)
				++deleted;
			pEnt->close();
		}
	}

	MyCaxaCmdMsg(
		_T("\n已删除 %d 个虚线实体（共选 %ld 个对象，找到 %zu 个虚线实体）。"),
		deleted,
		length,
		dashedEntities.size());
}

class CMyCaxaApp : public AcRxArxApp
{
public:
	CMyCaxaApp() : AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void* pkt)
	{
		AcRx::AppRetCode retCode = AcRxArxApp::On_kInitAppMsg(pkt);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GCrossCenter"),
			_T("CrossCenter"),
			ACRX_CMD_MODAL | CRX_CMD_USEPICKSET,
			&CmdCrossCenter);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GClusterObb"),
			_T("ClusterObb"),
			ACRX_CMD_MODAL | CRX_CMD_USEPICKSET,
			&CmdClusterObb);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GEntityObb"),
			_T("EntityObb"),
			ACRX_CMD_MODAL | CRX_CMD_USEPICKSET,
			&CmdEntityObb);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GBridgeStatus"),
			_T("BridgeStatus"),
			ACRX_CMD_MODAL,
			&CmdBridgeStatus);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GDeleteDashed"),
			_T("DeleteDashed"),
			ACRX_CMD_MODAL | CRX_CMD_USEPICKSET,
			&CmdDeleteDashed);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GAutoDim"),
			_T("AutoDim"),
			ACRX_CMD_MODAL | CRX_CMD_USEPICKSET,
			&CmdAutoDimension);

		crxedRegCmds->addCommand(
			_T("MyCaxaApp"),
			_T("GReadSelectedGeometry"),
			_T("ReadSelectedGeometry"),
			ACRX_CMD_MODAL | CRX_CMD_USEPICKSET,
			&CmdReadSelectedGeometry);

		crxutPrintf(
			_T("\n[MyCaxa] 插件已加载。可用命令: CrossCenter, ClusterObb, EntityObb, BridgeStatus, DeleteDashed, AutoDim, ReadSelectedGeometry"));
		ScheduleCaxaCommandBridgeStart();

		return retCode;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void* pkt)
	{
		AcRx::AppRetCode retCode = AcRxArxApp::On_kUnloadAppMsg(pkt);
		StopCaxaCommandBridge();
		crxedRegCmds->removeGroup(_T("MyCaxaApp"));
		return retCode;
	}

	virtual void RegisterServerComponents()
	{
	}
};

IMPLEMENT_ARX_ENTRYPOINT(CMyCaxaApp)
