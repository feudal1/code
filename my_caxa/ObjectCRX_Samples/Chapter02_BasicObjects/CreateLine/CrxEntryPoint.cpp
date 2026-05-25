// CreateLineEntryPoint.cpp : CCreateLineEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
#include "crxDefine.h"

#include "dbents.h"
#include "CRxDefine.h"
#include "dbsymtb.h"
#include "crxcmd.h"



//
#include "dbapserv.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


void CreateLine()
{

	// 在内存上创建一个新的CRxDbLine对象
	CRxGePoint3d ptStart(0, 0, 0);
	CRxGePoint3d ptEnd(100, 100, 0);
	CRxDbLine *pLine = new CRxDbLine(ptStart, ptEnd);

	// 获得指向块表的指针
	CRxDbBlockTable *pBlockTable;
	crxdbHostApplicationServices()->workingDatabase()->getSymbolTable(pBlockTable, CRxDb::kForRead);


	// 获得指向特定的块表记录（模型空间）的指针
	CRxDbBlockTableRecord *pBlockTableRecord;
	pBlockTable->getAt(CRXDB_MODEL_SPACE, pBlockTableRecord,CRxDb::kForWrite);

	// 将CRxDbLine类的对象添加到块表记录中
	CRxDbObjectId lineId;
	pBlockTableRecord->appendAcDbEntity(lineId, pLine);


	// 关闭图形数据库的各种对象
	pBlockTable->close();
	pBlockTableRecord->close();
	pLine->close();
	
}

//-----------------------------------------------------------------------------
//----- CCreateLineEntryPoint
class CCreateLineApp:public AcRxArxApp
{
public:
	CCreateLineApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateLine"),_T("GCreateLine"),_T("LCreateLine"),ACRX_CMD_MODAL,&CreateLine);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("CreateLine"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateLineApp)

