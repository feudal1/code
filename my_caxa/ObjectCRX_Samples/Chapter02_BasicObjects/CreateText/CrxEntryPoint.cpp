// CreateTextEntryPoint.cpp : CCreateTextEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "CreateEnts.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")
//添加文字对象
void CRXCreateText()
{
	// 创建单行文字
	CRxGePoint3d ptInsert(0, 4, 0);
	CCreateEnts::CreateText(ptInsert, _T("北京数码大方科技有限公司（CAXA)") ,CRxDbObjectId::kNull,2.5,0);
	// 创建多行文字
	ptInsert.set(0, 0, 0);
	CCreateEnts::CreateMText(ptInsert, _T("http://www.caxa.com"), CRxDbObjectId::kNull, 2.5, 10);
}
//-----------------------------------------------------------------------------
//----- CCreateTextEntryPoint
class CCreateTextApp:public AcRxArxApp
{
public:
	CCreateTextApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateText"),_T("GCreateText"),_T("LCreateText"),ACRX_CMD_MODAL,&CRXCreateText);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreateText"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateTextApp)