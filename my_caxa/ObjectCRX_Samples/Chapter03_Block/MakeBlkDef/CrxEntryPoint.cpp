// MakeBlkDefEntryPoint.cpp : CMakeBlkDefEntryPoint 

#include "stdafx.h"
#include "resource.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//-----------------------------------------------------------------------------

void  CRXAddBlk()
{
	// 获得当前图形数据库的块表
	CRxDbBlockTable *pBlkTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getBlockTable(pBlkTbl, CRxDb::kForWrite);
	// 创建新的块表记录
	CRxDbBlockTableRecord *pBlkTblRcd;
	pBlkTblRcd = new CRxDbBlockTableRecord();
	// 根据用户的输入设置块表记录的名称
	CxCHAR blkName[40];
	if (crxedGetStringB(CAXA::kFalse, _T("\n输入图块的名称："), blkName, _countof(blkName)) !=RTNORM)
	{
		pBlkTbl->close();
		delete pBlkTblRcd;
		return;
	}
	pBlkTblRcd->setName(blkName);
	// 将块表记录添加到块表中
	CRxDbObjectId blkDefId;
	pBlkTbl->add(blkDefId, pBlkTblRcd);
	pBlkTbl->close();
	// 向块表记录中添加实体
	CRxGePoint3d ptStart(-10, 0, 0), ptEnd(10, 0, 0);
	CRxDbLine *pLine1 = new CRxDbLine(ptStart, ptEnd); // 创建一条直线
	ptStart.set(0, -10, 0);
	ptEnd.set(0, 10, 0);
	CRxDbLine *pLine2 = new CRxDbLine(ptStart, ptEnd); // 创建一条直线
	CRxGeVector3d vecNormal(0, 0, 1);
	CRxDbCircle *pCircle = new CRxDbCircle(CRxGePoint3d::kOrigin,
		vecNormal, 6);
	CRxDbObjectId entId;
	pBlkTblRcd->appendAcDbEntity(entId, pLine1);
	pBlkTblRcd->appendAcDbEntity(entId, pLine2);
	pBlkTblRcd->appendAcDbEntity(entId, pCircle);
	// 关闭实体和块表记录
	pLine1->close();
	pLine2->close();
	pCircle->close();
	pBlkTblRcd->close();
}

//----- CMakeBlkDefEntryPoint
class CMakeBlkDefApp:public AcRxArxApp
{
public:
	CMakeBlkDefApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CrxBlk"),_T("GAddBlk"),_T("addblk"),CRX_CMD_MODAL,&CRXAddBlk);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CrxBlk"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CMakeBlkDefApp)