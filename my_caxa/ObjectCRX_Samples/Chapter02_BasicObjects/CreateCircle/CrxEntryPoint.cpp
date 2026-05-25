// CreateCircleEntryPoint.cpp : CCreateCircleEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "gearc3d.h"
#include "CreateEnts.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CreateCircle()
{
	// “圆心、半径”法创建一个圆
	CRxGePoint3d ptCenter(100, 100, 0);
	CCreateEnts::CreateCircle(ptCenter, 20);
	// 两点法创建一个圆
	CRxGePoint2d pt1(70, 100);
	CRxGePoint2d pt2(130, 100);
	CCreateEnts::CreateCircle(pt1, pt2);
	// 三点法创建一个圆
	pt1.set(60, 100);
	pt2.set(140, 100);
	CRxGePoint2d pt3(100, 60);
	CCreateEnts::CreateCircle(pt1, pt2, pt3);
}
//-----------------------------------------------------------------------------
//----- CCreateCircleEntryPoint
class CCreateCircleApp:public AcRxArxApp
{
public:
	CCreateCircleApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);
		crxedRegCmds->addCommand(_T("CreateCircle"),_T("GCreateCircle"),_T("LCreateCircle"),ACRX_CMD_MODAL,&CreateCircle);
		// TODO: Add your initialization code here

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreateCircle"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateCircleApp)