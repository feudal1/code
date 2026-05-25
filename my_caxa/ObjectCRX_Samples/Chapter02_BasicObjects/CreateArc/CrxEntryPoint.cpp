// CreateArcEntryPoint.cpp : CCreateArcEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "CreateEnts.h"
#include "Calculation.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")


void CRXCreateArc()
{
	// 创建位于XOY平面上的圆弧
	AcGePoint2d ptCenter(50, 50);
	CCreateEnts::CreateArc(ptCenter, 100 * sqrt(2.0)/2, 5 * CCalculation::PI() / 4, 7 * CCalculation::PI() / 4);
	// 三点法创建圆弧
	AcGePoint2d ptStart(100, 0);
	AcGePoint2d ptOnArc(120, 50);
	AcGePoint2d ptEnd(100, 100);
	CCreateEnts::CreateArc(ptStart, ptOnArc, ptEnd);
	// “起点、圆心、终点”创建圆弧
	ptStart.set(100, 100);
	ptCenter.set(50, 50);
	ptEnd.set(0, 100);
	CCreateEnts::CreateArcSCE(ptStart, ptCenter, ptEnd);
	// “起点、圆心、圆弧角度”创建圆弧
	ptStart.set(0, 100);
	ptCenter.set(50, 50);
	CCreateEnts::CreateArc(ptStart, ptCenter, CCalculation::PI() / 2);
}
//-----------------------------------------------------------------------------
//----- CCreateArcEntryPoint
class CCreateArcApp:public AcRxArxApp
{
public:
	CCreateArcApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateArc"),_T("GCreateArc"),_T("LCreateArc"),ACRX_CMD_MODAL,&CRXCreateArc);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreateArc"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateArcApp)