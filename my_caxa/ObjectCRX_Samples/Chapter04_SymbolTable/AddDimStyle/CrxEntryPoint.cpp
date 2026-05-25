// AddDimStyleEntryPoint.cpp : CAddDimStyleEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "dbapserv.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "dbsymtb.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXAddDimStyle()
{
	// 获得要创建的标注样式名称
	CxCHAR styleName[100];
	if (crxedGetString(CAXA::kFalse, _T("\n输入新样式的名称："),styleName) != RTNORM)
	{
		return;
	}
	// 获得当前图形的标注样式表
	CRxDbDimStyleTable *pDimStyleTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getDimStyleTable(pDimStyleTbl, CRxDb::kForWrite);
	if (pDimStyleTbl->has(styleName))
	{
		pDimStyleTbl->close();
		return;
	}
	// 创建新的标注样式表记录
	CRxDbDimStyleTableRecord *pDimStyleTblRcd;
	pDimStyleTblRcd = new CRxDbDimStyleTableRecord();
	// 设置标注样式的特性
	pDimStyleTblRcd->setName(styleName); // 样式名称
	pDimStyleTblRcd->setDimasz(3); // 箭头长度
	pDimStyleTblRcd->setDimexe(3); // 尺寸界线与标注点的偏移量
	pDimStyleTblRcd->setDimtad(1); // 文字位于标注线的上方
	pDimStyleTblRcd->setDimtxt(3); // 标注文字的高度
	// 将标注样式表记录添加到标注样式表中
	pDimStyleTbl->add(pDimStyleTblRcd);
	pDimStyleTblRcd->close();
	pDimStyleTbl->close();
}


//-----------------------------------------------------------------------------
//----- CAddDimStyleEntryPoint
class CAddDimStyleApp:public AcRxArxApp
{
public:
	CAddDimStyleApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("MyStyle"),_T("GMyStyle"),_T("LMyStyle"),ACRX_CMD_MODAL,&CRXAddDimStyle);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("MyStyle"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CAddDimStyleApp)