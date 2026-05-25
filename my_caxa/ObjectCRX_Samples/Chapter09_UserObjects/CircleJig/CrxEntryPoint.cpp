// ElipsJigEntryPoint.cpp : CElipsJigEntryPoint 

#include "stdafx.h"
#include "resource.h"

#include "dbjig.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "crxutcds.h"
#include "dbid.h"
#include "assert.h"
#include "dbsymtb.h"
#include "dbidar.h"
#include "dbents.h"
#include "dbapserv.h"
#include "dbdict.h"
#include "dbsymtb.h"
#include "geassign.h"
#include "dbhandle.h"
#include "dbelipse.h"

#include "rxdict.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void	createCircle();
//-----------------------------------------------------------------------------
//----- CElipsJigEntryPoint
class CElipsJigApp:public AcRxArxApp
{
public:
	CElipsJigApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CircleJigApp"),_T("GCircleJig"),_T("CircleJig"),ACRX_CMD_MODAL,&createCircle);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CircleJigApp"));

		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};


/************************************
类名：CircleJig
类说明：圆动态拖画类
************************************/

class CircleJig : public CRxEdJig
{
/*public:
	CRX_DECLARE_DYNCREATE(CircleJig) */;

public:
	CircleJig(const CRxGePoint3d&);
	void doIt();  /*该函数创建一个圆对象，然后使用jig填充*/
	virtual DragStatus sampler();  /* 该函数有拖动函数调用，以获取一个样本输入*/
	virtual CAXA::Boolean update();
	virtual CRxDbEntity* entity() const;

private:
	CRxDbCircle *mpCircle;
	CRxGePoint3d mCenterPt;
	double mRadius;
};


CircleJig::CircleJig(
	const CRxGePoint3d& pt)
	: mCenterPt(pt),
	mRadius(0.5)
{
	
}


void	CircleJig::doIt()
{
	//初始化拖画圆弧，并设置必要的参数
	mpCircle = new CRxDbCircle();
	mpCircle->setCenter(mCenterPt);
	mpCircle->setRadius(mRadius);

	//开始拖画
	CRxEdJig::DragStatus stat = drag();

	//将圆弧添加进数据库
	append();
}


CRxEdJig::DragStatus CircleJig::sampler()
{
	DragStatus stat;

	setUserInputControls((UserInputControls)
		(CRxEdJig::kAccept3dCoordinates
		| CRxEdJig::kNoNegativeResponseAccepted
		| CRxEdJig::kNoZeroResponseAccepted));

	//获得拖画圆弧半径
	stat = acquireDist( mRadius );


	return stat;
}

CAXA::Boolean	CircleJig::update()
{
	//更新拖画圆弧半径
	mpCircle->setRadius(mRadius);

	return CAXA::kTrue;
}

CRxDbEntity* CircleJig::entity() const
{
	//返回拖画圆弧
	return mpCircle;
}

void	createCircle()
{
	CRxGePoint3d tempPt;

	//获得圆心
    if( RTNORM != acedGetPoint(NULL, _T("\n输入圆心点"),asDblArray(tempPt)) )
	{
		assert(0);
		return;
	}

	//创建动态拖画圆对象
	CircleJig *pJig	= new CircleJig(tempPt);

	//开始动态拖画
	pJig->doIt();

	//删除动态拖画对象
	delete pJig;
}



IMPLEMENT_ARX_ENTRYPOINT(CElipsJigApp)