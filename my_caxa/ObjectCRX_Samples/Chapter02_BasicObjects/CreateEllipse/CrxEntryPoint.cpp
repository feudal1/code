// CreateEllipseEntryPoint.cpp : CCreateEllipseEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "CreateEnts.h"
#include "Calculation.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//创建椭圆
void CRXCreateEllipse()
{
	// 使用中心点、所在平面、长轴矢量和短长轴比例来创建椭圆
	CRxGeVector3d vecNormal(0, 0, 1);
	CRxGeVector3d majorAxis(40, 0, 0);
	CRxDbObjectId entId;
	entId = CreateEnts::CreateEllipse(CRxGePoint3d::kOrigin, vecNormal,
		majorAxis, 0.5);
	// 使用外接矩形来创建椭圆
	CRxGePoint2d pt1(60, 80), pt2(140, 120);
	CreateEnts::CreateEllipse(pt1, pt2);
}

//创建样条线
void CRXCreateSpline()
{
	// 使用样本点直接创建样条曲线
	CRxGePoint3d pt1(0, 0, 0), pt2(10, 30, 0), pt3(60, 80, 0), pt4(100, 100,
		0);
	CRxGePoint3dArray points;
	points.append(pt1);
	points.append(pt2);
	points.append(pt3);
	points.append(pt4);
	CreateEnts::CreateSpline(points);
	// 指定起始点和终止点的切线方向，创建样条曲线
	pt2.set(30, 10, 0);
	pt3.set(80, 60, 0);
	points.removeSubArray(0, 3);
	points.append(pt1);
	points.append(pt2);
	points.append(pt3);
	points.append(pt4);
	CRxGeVector3d startTangent(5, 1, 0);
	CRxGeVector3d endTangent(5, 1, 0);
	CreateEnts::CreateSpline(points, startTangent, endTangent);
}
//-----------------------------------------------------------------------------
//----- CCreateEllipseEntryPoint
class CCreateEllipseApp:public AcRxArxApp
{
public:
	CCreateEllipseApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CreateEllipse"),_T("GCreateEllipse"),_T("LCreateEllipse"),ACRX_CMD_MODAL,&CRXCreateEllipse);
		crxedRegCmds->addCommand(_T("CreateSpline"),_T("GCreateSpline"),_T("LCreateSpline"),ACRX_CMD_MODAL,&CRXCreateSpline);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		
		crxedRegCmds->removeGroup(_T("CreateEllipse"));
		crxedRegCmds->removeGroup(_T("CreateSpline"));
		// TODO: Unload dependencies here
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCreateEllipseApp)