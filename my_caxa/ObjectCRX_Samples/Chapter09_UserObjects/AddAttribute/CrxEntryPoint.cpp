// AddAttributeEntryPoint.cpp : CAddAttributeEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "PipeAttribute.h"
//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//-----------------------------------------------------------------------------

 

/*--------------------------------------------------------------------
  函数说明：添加自定义对象到数据库命名字典中
---------------------------------------------------------------------*/
static void CRXAddAttribute(void)
{
	CRxDbObjectId dictObjId,eId, attId;

	//获得数据库命名字典
	CRxDbDictionary *pNameObjDict, *pDict;
	crxdbHostApplicationServices()->workingDatabase()
		->getNamedObjectsDictionary(pNameObjDict,
		CRxDb::kForWrite);

	// 检查所要添加的字典项是否已经存在
	if (pNameObjDict->getAt(_T("MyDict"), (CRxDbObject*&)pDict,
		CRxDb::kForWrite) == CDraft::eKeyNotFound)
	{
		pDict = new CRxDbDictionary;
		pNameObjDict->setAt(_T("MyDict"), pDict, dictObjId);
		pDict->close();
	}
	pNameObjDict->close();

	// 	判断词典中的属性是否创建	
	CPipeAttribute* pAttribute;
	crxdbOpenObject(pDict, dictObjId, CRxDb::kForWrite);
	pDict->getAt (_T("属性"),attId);
	if(attId!= CRxDbObjectId::kNull )
	{
		//如果已经创建则输出数据
		crxdbOpenObject(pAttribute, attId, CRxDb::kForRead);
		crxutPrintf(_T("\n管径：%4.2f " ),pAttribute->m_dRadius);
		crxutPrintf(_T("\n壁厚：%4.2f " ),pAttribute->m_dThickness );
		crxutPrintf(_T("\n埋深：%4.2f " ),pAttribute->m_dDeep );
		crxutPrintf(_T("\n材质：%s " ),pAttribute->m_cMaterial  );
	}
	else
	{
		//没有则创建属性
		pAttribute = new CPipeAttribute(NULL);
		pDict->setAt(_T("属性"), pAttribute, attId);
	}
	//关闭对象
	pDict->close();
	pAttribute->close();


} ;
//----- CAddAttributeEntryPoint
class CAddAttributeApp:public AcRxArxApp
{
public:
	CAddAttributeApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("customObject"),_T("GAddAttribute"),_T("addattribute"),CRX_CMD_MODAL,&CRXAddAttribute);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

		crxedRegCmds->removeGroup(_T("customObject"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CAddAttributeApp)