// GetEntsOnLayerEntryPoint.cpp : CGetEntsOnLayerEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "dbapserv.h"
#include "dbsymtb.h"
#include "crxutcds.h"
#include "dbents.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXGetEnts()
{
	// 判断是否存在名称为“测试”的图层
	CRxDbLayerTable *pLayerTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getSymbolTable(pLayerTbl, CRxDb::kForRead);
	if (!pLayerTbl->has(_T("测试")))
	{
		crxutPrintf(_T("\n当前图形中未包含\"测试\"图层!"));
		pLayerTbl->close();
		return;
	}
	CRxDbObjectId layerId; // “测试”图层的ID
	pLayerTbl->getAt(_T("测试"), layerId);
	pLayerTbl->close();
	// 获得当前数据库的块表
	CRxDbBlockTable *pBlkTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getBlockTable(pBlkTbl, CRxDb::kForRead);
	// 获得模型空间的块表记录
	CRxDbBlockTableRecord *pBlkTblRcd;
	pBlkTbl->getAt(CRXDB_MODEL_SPACE, pBlkTblRcd,
		CRxDb::kForRead);
	pBlkTbl->close();
	// 创建块表记录遍历器
	CRxDbBlockTableRecordIterator *pItr; // 块表记录遍历器

	pBlkTblRcd->newIterator(pItr,true,true);
	CRxDbEntity *pEnt; // 遍历的临时实体指针

	for ( ; !pItr->done(); pItr->step())
	{
		// 利用遍历器获得每一个实体
		pItr->getEntity(pEnt, CRxDb::kForWrite);
		// 是否在“测试”图层上
		if (pEnt->layerId() == layerId)
		{
			// 是否是直线
			CRxDbLine *pLine = CRxDbLine::cast(pEnt);
			if (pLine != NULL)
			{
				pLine->setColorIndex(1); // 将直线的颜色修改为红色
			}
		}
		// 注意需要关闭实体
		pEnt->close();
	}
	delete pItr; // 遍历器使用完毕之后一定要删除！
	pBlkTblRcd->close();
}

//-----------------------------------------------------------------------------
//----- CGetEntsOnLayerEntryPoint
class CGetEntsOnLayerApp:public AcRxArxApp
{
public:
	CGetEntsOnLayerApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("GetEnts"),_T("GGetEnts"),_T("LGetEnts"),ACRX_CMD_MODAL,&CRXGetEnts);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("GetEnts"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CGetEntsOnLayerApp)