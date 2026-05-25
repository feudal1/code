// CreatePolylineEntryPoint.cpp : CCreatePolylineEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "CreateEnts.h"
#include "Calculation.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CreatePolyline()
{
	// 创建仅包含一段直线的多段线
	CRxGePoint2d ptStart(0, 0), ptEnd(100, 100);
	CCreateEnts::CreatePolyline(ptStart, ptEnd, 1);
	// 创建正多边形
	CCreateEnts::CreatePolygon(CRxGePoint2d::kOrigin,6,30,0,1);
	// 创建矩形
	CRxGePoint2d pt(60, 70);
	CCreateEnts::CreateRectangle(pt, ptEnd, 1);
	//创建圆
	pt.set(50, 50);
	CCreateEnts::CreatePolyCircle(pt, 30, 1);
	// 创建圆弧
	CCreateEnts::CreatePolyArc(pt, 50, CCalculation::GtoR(45),CCalculation::GtoR(225), 1);
}
//-----------------------------------------------------------------------------
//----- CCreatePolylineEntryPoint
class CCreatePolylineApp:public AcRxArxApp
{
public:
	CCreatePolylineApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreatePolyline"),_T("GCreatePolyline"),_T("LCreatePolyline"),ACRX_CMD_MODAL,&CreatePolyline);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreatePolyline"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreatePolylineApp)