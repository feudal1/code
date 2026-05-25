// AddTextStyleEntryPoint.cpp : CAddTextStyleEntryPoint 

#include "stdafx.h"
#include "resource.h"

//-----------------------------------------------------------------------------



#define szRDS _RXST("")

//-----------------------------------------------------------------------------


 




void CRXTextStyle()
{
	CRxDbDatabase *pDb = crxdbHostApplicationServices()->workingDatabase();

	CRxDbObjectId syTxtId;
	CRxDbTextStyleTable* pTextStyleTbl = NULL;
	if ( CDraft::eOk != pDb->getTextStyleTable(pTextStyleTbl, CRxDb::kForWrite))
	{
		return;
	}

	if (!pTextStyleTbl->has(_T("newTxtStyle")))
	{
		CRxDbTextStyleTableRecord *pTxtStyle = new CRxDbTextStyleTableRecord;
		//设置文字样式 名称
		pTxtStyle->setName(_T("newTxtStyle"));
		//西文字体
		pTxtStyle->setEFont(_T("simsun"));
		//中文字体
		pTxtStyle->setCFont(_T("simsun"));
		//倾斜角
		pTxtStyle->setObliquingAngle(0.0);
		//缺省字高
		pTxtStyle->setTextSize(10);
		//西文宽度系数
		pTxtStyle->setXScaleChina(1.0);
		//西文宽度系数
		pTxtStyle->setXScaleWest(0.5);
		//字符间距
		pTxtStyle->setXIntFac(0.0);
		//行度系数
		pTxtStyle->setYIntFac(2.0);

		if ( pTextStyleTbl->add( syTxtId, pTxtStyle) != CDraft::eOk)
		{
			pTxtStyle->close();
			pTextStyleTbl->close();
			return;
		}
		pTxtStyle->close();
	}        
	pTextStyleTbl->close();

}

//----- CAddTextStyleEntryPoint
class CAddTextStyleApp:public AcRxArxApp
{
public:
	CAddTextStyleApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here

	 
		crxedRegCmds->addCommand(_T("CrxStyle"),_T("GAddTextStyle"),_T("addtextstyle"),CRX_CMD_MODAL,&CRXTextStyle);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("CrxStyle"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CAddTextStyleApp)