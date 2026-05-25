// HelloWordMenuEntryPoint.cpp : CHelloWordMenuEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxutcds.h"
#include "CrxCusUI.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")
#pragma comment(lib,"CrxUi.lib")
#define CMDchenliao cmdHello1()

HINSTANCE g_hdllInstance;

void cmdHello1()
{
	crxutPrintf(_T("\nHello World!"));
}  
void cmdHello2()
{
	crxutPrintf(_T("\nHello World!"));
}  
void cmdHello3()
{
	crxutPrintf(_T("\nHello World!"));
}  

void cmdHello4()
{
	crxutPrintf(_T("\nHello World!"));
} 

//在标题栏中添加Hello按钮
void cmdHello()
{
	CRxUIManager* CrxUI = crxUIManager;

	HBITMAP   hBitmap;

	
	hBitmap = (HBITMAP)::LoadImage(   
		g_hdllInstance,   
		MAKEINTRESOURCE(IDB_BITMAP_SMALL1),                           // 图片全路径  
		IMAGE_BITMAP,                          // 图片格式  
		0,0,LR_COPYFROMRESOURCE|LR_CREATEDIBSECTION);

	
	HBITMAP   hBitmapLarge = (HBITMAP)::LoadImage(   
		g_hdllInstance,   
		MAKEINTRESOURCE(IDB_BITMAP_LARGE),                           // 图片全路径  
		IMAGE_BITMAP,                          // 图片格式  
		0,0,LR_COPYFROMRESOURCE|LR_CREATEDIBSECTION);




	//初始化当前CRX中category中结构
	CRxRibbonBar* pRibbonBar = CrxUI->getCRxRibbonBar();
	CRxRibbonTab* pRibbonTab = NULL;
	if (pRibbonBar)
	{
		//添加category,获取当前category添加后结构
		pRibbonTab = pRibbonBar->AppendRibbonTab(_T("MyTab"), _T("MyTab"), TRUE);
	}


	//添加Panel ,获取添加后结构
	CRxRibbonPanel* pRibbonPanel = NULL;
	if(pRibbonTab)
	{
		pRibbonPanel = pRibbonTab->AppendRibbonPanel(_T("my panel"), _T("my panel text"),(ULONG_PTR)pRibbonBar );

	}

	if(pRibbonPanel)
	{
		//添加Button
		CRxRibbonButton *pBtn = pRibbonPanel->AppendRibbonButton(_T(" button1"), _T("it's my button"),hBitmap, 0, (ULONG_PTR)pRibbonPanel,_T("GHello1"));


	}

	//str = _T("D:\\res\\DraftToolOptionSmall.bmp");
	hBitmap = (HBITMAP)::LoadImage(   
		g_hdllInstance,   
		MAKEINTRESOURCE(IDB_BITMAP_SMALL2),     // 图片全路径  
		IMAGE_BITMAP,                          // 图片格式  
		0,0,LR_COPYFROMRESOURCE|LR_CREATEDIBSECTION);



	if(pRibbonPanel)
	{
		//添加button
		CRxRibbonButton *pBtn = pRibbonPanel->AppendRibbonButton(_T(" button2"), _T("it's my button"),hBitmap, 0,(ULONG_PTR)pRibbonPanel,_T("GHello2"));


	}
	if(pRibbonPanel)
	{
		//添加button
		CRxRibbonButton *pBtn = pRibbonPanel->AppendRibbonButton(_T(" button3"), _T("it's my button"),hBitmap, 0,(ULONG_PTR)pRibbonPanel,_T("GHello3"));


	}
	if(pRibbonPanel)
	{
		//添加button
		CRxRibbonButton *pBtn = pRibbonPanel->AppendRibbonButton(_T(" button4"), _T("it's my button"),hBitmap, hBitmapLarge,(ULONG_PTR)pRibbonPanel,_T("GHello4"));


	}



}

//-----------------------------------------------------------------------------
//----- CHelloWordMenuEntryPoint
class CHelloWordMenuApp:public AcRxArxApp
{
public:
	CHelloWordMenuApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);
		g_hdllInstance = m_hdllInstance;
		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("HelloApp"),_T("GHello"),_T("Hello"),ACRX_CMD_MODAL,&cmdHello);
		crxedRegCmds->addCommand(_T("HelloApp1"),_T("GHello1"),_T("Hello1"),ACRX_CMD_MODAL,&cmdHello1);
		crxedRegCmds->addCommand(_T("HelloApp2"),_T("GHello2"),_T("Hello2"),ACRX_CMD_MODAL,&cmdHello2);
		crxedRegCmds->addCommand(_T("HelloApp3"),_T("GHello3"),_T("Hello3"),ACRX_CMD_MODAL,&cmdHello3);
		crxedRegCmds->addCommand(_T("HelloApp4"),_T("GHello4"),_T("Hello4"),ACRX_CMD_MODAL,&cmdHello4);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);
		crxedRegCmds->removeGroup(_T("HelloApp"));
		crxedRegCmds->removeGroup(_T("HelloApp1"));
		crxedRegCmds->removeGroup(_T("HelloApp2"));
		crxedRegCmds->removeGroup(_T("HelloApp3"));
		crxedRegCmds->removeGroup(_T("HelloApp4"));

		// TODO: Unload dependencies here
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CHelloWordMenuApp)