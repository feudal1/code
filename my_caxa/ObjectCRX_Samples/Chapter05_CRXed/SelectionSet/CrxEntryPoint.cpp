// Hello1EntryPoint.cpp : CHello1EntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXSelectEnt()
{
	crx_point pt1, pt2;
	struct resbuf *pointlist = NULL; // 结果缓冲区链表
	crx_name ssname; // 选择集的图元名
	pt1[X] = pt1[Y] = pt1[Z] = 0.0;
	pt2[X] = pt2[Y] = 5.0; pt2[Z] = 0.0;
	// 如果已经选择到了实体，就获得当前的PICKFIRST选择集
	// 否则提示用户选择实体
	TCHAR tcKWord[128];

	crxedInitGet(NULL, _T("M1 M2 M3 M4 M5"));
	crxedGetKword(_T("选择模式<默认(M1)>/<上一个选择集(M2)>/<上一个对象(M3)>/<窗口(M4)>/<全部(M5)>"), tcKWord);

	if( (_tcscmp(tcKWord, _T("M1")) == 0) )
		crxedSSGet(NULL, NULL, NULL, NULL, ssname);
	else if(_tcscmp(tcKWord, _T("M2")) == 0)	// 选择最近创建的选择集
		crxedSSGet(_T("P"), NULL, NULL, NULL, ssname);
	else if(_tcscmp(tcKWord, _T("M3")) == 0)	// 选择最后一次创建的可见实体
		crxedSSGet(_T("L"), NULL, NULL, NULL, ssname);
	else if( _tcscmp(tcKWord, _T("M4")) == 0)// 选择位于角点(0,0)和(5,5)组成的窗口内所有的实体
		crxedSSGet(_T("W"), pt1, pt2, NULL, ssname);
	else if( _tcscmp(tcKWord, _T("M5")) == 0 )	// 选择图形数据库中所有的实体
		crxedSSGet(_T("A"), NULL, NULL, NULL, ssname);

	long length;
	crxedSSLength(ssname, &length);
	if (length < 0)
	{
		length = 0;
	}
	crxutPrintf(_T("\n实体数:%d"), length);
 
	crxedSSFree(ssname);
}


void CRXFilterSelect()
{
	struct resbuf *rb; // 结果缓冲区链表215
	crx_name ssname;
	rb = crxutBuildList(RTDXF0, _T("MTEXT"), // 实体类型			
		RTNONE);
	// 选择文字
	crxedSSGet(_T("X"), NULL, NULL, rb, ssname);
	long length;
	crxedSSLength(ssname, &length);
	crxutPrintf(_T("\n实体数:%d"), length);
	crxutRelRb(rb);
	crxedSSFree(ssname);
}


//-----------------------------------------------------------------------------
//----- CHello1EntryPoint
class CHello1App:public AcRxArxApp
{
public:
	CHello1App():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("CRXSelectSet"),_T("GSelectEnt"),_T("selectEnt"),CRX_CMD_MODAL,&CRXSelectEnt);
		crxedRegCmds->addCommand(_T("CRXSelectSet"),_T("GFilterSelect"),_T("filterselect"),CRX_CMD_MODAL,&CRXFilterSelect);


		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("CRXSelectSet"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CHello1App)
