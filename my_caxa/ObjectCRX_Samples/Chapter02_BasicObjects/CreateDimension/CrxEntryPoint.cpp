// CreateDimensionEntryPoint.cpp : CCreateDimensionEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "Calculation.h"
#include "CreateEnts.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//添加标注
void CRXCreateDimension()
{
	// 指定起始点位置
	CRxGePoint3d pt1(200, 160, 0);
	CRxGePoint3d pt2= CCalculation::RelativePoint(pt1, -40, 0);
	CRxGePoint3d pt3 = CCalculation::PolarPoint(pt2, 7 * CCalculation::PI() / 6, 20);
	CRxGePoint3d pt4 = CCalculation::RelativePoint(pt3, 6, -10);
	CRxGePoint3d pt5 = CCalculation::RelativePoint(pt1, 0, -20);
	// 绘制外轮廓线
	CCreateEnts::CreateLine(pt1, pt2);
	CCreateEnts::CreateLine(pt2, pt3);
	CCreateEnts::CreateLine(pt3, pt4);
	CCreateEnts::CreateLine(pt4, pt5);
	CCreateEnts::CreateLine(pt5, pt1);
	// 绘制圆形
	CRxGePoint3d ptCenter1, ptCenter2;
	ptCenter1 = CCalculation::RelativePoint(pt3, 16, 0);
	ptCenter2 = CCalculation::RelativePoint(ptCenter1, 25, 0);
	CCreateEnts::CreateCircle(ptCenter1, 3);
	CCreateEnts::CreateCircle(ptCenter2, 4);
	CRxGePoint3d ptTemp1, ptTemp2;
	// 水平标注
	ptTemp1 = CCalculation::RelativePoint(pt1, -20, 3);
	CCreateEnts::CreateDimRotated(pt1, pt2, ptTemp1, 0);
	// 垂直标注
	ptTemp1 = CCalculation::RelativePoint(pt1, 4, 10);
	CCreateEnts::CreateDimRotated(pt1, pt5, ptTemp1, CCalculation::PI() / 2);
	// 转角标注
	ptTemp1 = CCalculation::RelativePoint(pt3, -3, -6);
	CCreateEnts::CreateDimRotated(pt3, pt4, ptTemp1, 7 * CCalculation::PI() / 4);
	// 对齐标注
	ptTemp1 = CCalculation::RelativePoint(pt2, -3, 4);
	CCreateEnts::CreateDimAligned(pt2, pt3, ptTemp1,CRxGeVector3d(4, 10, 0), _T("new position"));
	// 角度标注
	ptTemp1 = CCalculation::RelativePoint(pt5, -5, 5);
	CCreateEnts::CreateDim3PtAngular(pt5, pt1, pt4, ptTemp1);
	// 半径标注
	ptTemp1 = CCalculation::PolarPoint(ptCenter1, CCalculation::PI() / 4, 3);
	CCreateEnts::CreateDimRadial(ptCenter1, ptTemp1, -3);
	// 直径标注
	ptTemp1 = CCalculation::PolarPoint(ptCenter2, CCalculation::PI() / 4, 4);
	ptTemp2 = CCalculation::PolarPoint(ptCenter2, CCalculation::PI() / 4, -4);
	CCreateEnts::CreateDimDiametric(ptTemp1, ptTemp2, 0);
	// 坐标标注
	CCreateEnts::CreateDimOrdinate(ptCenter2, CRxGeVector3d(0, -10, 0),CRxGeVector3d(10, 0, 0));
}
//-----------------------------------------------------------------------------
//----- CCreateDimensionEntryPoint
class CCreateDimensionApp:public AcRxArxApp
{
public:
	CCreateDimensionApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateDimension"),_T("GCreateDimension"),_T("LCreateDimension"),ACRX_CMD_MODAL,&CRXCreateDimension);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CreateDimension"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateDimensionApp)